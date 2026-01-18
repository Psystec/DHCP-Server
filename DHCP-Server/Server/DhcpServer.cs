using System;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Net.NetworkInformation;
using System.Threading.Tasks;
using DHCP_Server.Config;
using DHCP_Server.Logging;
using DHCP_Server.Leases;
using DHCP_Server.Models;

namespace DHCP_Server.Server
{
    public class DhcpServer
    {
        private UdpClient _server;
        private readonly DhcpConfig _config;
        private readonly Logger _logger;
        private readonly LeaseManager _leaseManager;
        private bool _running = false;

        public DhcpServer(DhcpConfig config)
        {
            _config = config;
            _logger = new Logger();
            _leaseManager = new LeaseManager(_logger);

            // Add reservations to lease manager
            foreach (var reservation in _config.Reservations)
            {
                AddReservation(reservation.Key, reservation.Value);
            }
        }

        private void AddReservation(string mac, string ip)
        {
            byte[] macBytes = mac.Split('-', ':').Select(s => Convert.ToByte(s, 16)).ToArray();
            var lease = new DhcpLease
            {
                MacAddress = macBytes,
                IpAddress = IPAddress.Parse(ip),
                ExpiresAt = DateTime.MaxValue,
                IsReserved = true,
                LastRenewed = DateTime.Now
            };
            _leaseManager.AddOrUpdateLease(lease);
            _logger.Info($"Added reservation: {mac} -> {ip}");
        }

        public async Task StartAsync()
        {
            _server = new UdpClient(67);
            _server.EnableBroadcast = true;
            _running = true;

            _logger.Info("=== DHCP Server Started ===");
            _logger.Info($"Server IP: {_config.ServerIp}");
            _logger.Info($"IP Range: {_config.StartIp} - {_config.EndIp}");
            _logger.Info($"Subnet: {_config.SubnetMask}");
            _logger.Info($"Gateway: {_config.Gateway}");
            _logger.Info($"DNS: {_config.DnsServer}" +
                        (!string.IsNullOrEmpty(_config.SecondaryDns) ? $", {_config.SecondaryDns}" : ""));
            _logger.Info($"Lease Duration: {_config.LeaseDuration}s");

            // Start cleanup task
            _ = Task.Run(async () => await CleanupTaskAsync());

            while (_running)
            {
                try
                {
                    var result = await _server.ReceiveAsync();
                    _ = Task.Run(() => ProcessDhcpPacketAsync(result.Buffer, result.RemoteEndPoint));
                }
                catch (Exception ex)
                {
                    _logger.Error($"Receive error: {ex.Message}");
                }
            }
        }

        private async Task CleanupTaskAsync()
        {
            while (_running)
            {
                await Task.Delay(60000); // Check every minute
                _leaseManager.CleanupExpiredLeases();
            }
        }

        private async Task ProcessDhcpPacketAsync(byte[] data, IPEndPoint remoteEp)
        {
            try
            {
                if (data.Length < 240)
                {
                    _logger.Warn("Received malformed packet (too short)");
                    return;
                }

                // Validate magic cookie
                if (data[236] != 99 || data[237] != 130 || data[238] != 83 || data[239] != 99)
                {
                    _logger.Warn("Invalid DHCP magic cookie");
                    return;
                }

                byte[] transactionId = new byte[4];
                Array.Copy(data, 4, transactionId, 0, 4);

                byte[] clientMac = new byte[6];
                Array.Copy(data, 28, clientMac, 0, 6);

                DhcpMessageType? messageType = GetMessageType(data);
                if (!messageType.HasValue)
                {
                    _logger.Warn("No message type in DHCP packet");
                    return;
                }

                string macString = BitConverter.ToString(clientMac);
                string hostname = GetHostname(data);

                _logger.Info($"Received {messageType} from {macString}" +
                           (!string.IsNullOrEmpty(hostname) ? $" ({hostname})" : ""));

                switch (messageType.Value)
                {
                    case DhcpMessageType.Discover:
                        await SendOfferAsync(data, clientMac, transactionId, hostname);
                        break;
                    case DhcpMessageType.Request:
                        await SendAckAsync(data, clientMac, transactionId, hostname);
                        break;
                    case DhcpMessageType.Release:
                        ReleaseLease(clientMac);
                        break;
                    case DhcpMessageType.Decline:
                        DeclineIp(data, clientMac);
                        break;
                }
            }
            catch (Exception ex)
            {
                _logger.Error($"Packet processing error: {ex.Message}");
            }
        }

        private DhcpMessageType? GetMessageType(byte[] data)
        {
            int i = 240;
            while (i < data.Length - 2)
            {
                byte option = data[i];
                if (option == 255) break;
                if (option == 0) { i++; continue; }

                if (i + 1 >= data.Length) break;
                byte length = data[i + 1];

                if (option == 53 && length == 1 && i + 2 < data.Length)
                {
                    return (DhcpMessageType)data[i + 2];
                }
                i += 2 + length;
            }
            return null;
        }

        private string GetHostname(byte[] data)
        {
            int i = 240;
            while (i < data.Length - 2)
            {
                byte option = data[i];
                if (option == 255) break;
                if (option == 0) { i++; continue; }

                if (i + 1 >= data.Length) break;
                byte length = data[i + 1];

                if (option == 12 && length > 0) // Hostname option
                {
                    if (i + 2 + length <= data.Length)
                    {
                        return System.Text.Encoding.ASCII.GetString(data, i + 2, length);
                    }
                }
                i += 2 + length;
            }
            return null;
        }

        private IPAddress GetRequestedIp(byte[] data)
        {
            int i = 240;
            while (i < data.Length - 2)
            {
                byte option = data[i];
                if (option == 255) break;
                if (option == 0) { i++; continue; }

                if (i + 1 >= data.Length) break;
                byte length = data[i + 1];

                if (option == 50 && length == 4) // Requested IP option
                {
                    if (i + 2 + 4 <= data.Length)
                    {
                        byte[] ipBytes = new byte[4];
                        Array.Copy(data, i + 2, ipBytes, 0, 4);
                        return new IPAddress(ipBytes);
                    }
                }
                i += 2 + length;
            }
            return null;
        }

        private async Task<bool> IsIpAvailableAsync(string ip)
        {
            // Check if declined
            if (_leaseManager.IsIpDeclined(ip))
                return false;

            // Ping to check availability
            try
            {
                using (var ping = new Ping())
                {
                    var reply = await ping.SendPingAsync(ip, 100);
                    if (reply.Status == IPStatus.Success)
                    {
                        _logger.Warn($"IP {ip} is already in use (ping successful)");
                        return false;
                    }
                }
            }
            catch { /* Ignore ping errors */ }

            return true;
        }

        private async Task<IPAddress> GetAvailableIpAsync(byte[] clientMac)
        {
            string macString = BitConverter.ToString(clientMac);
            var existingLease = _leaseManager.GetLease(macString);

            // Check if client has existing lease
            if (existingLease != null && existingLease.ExpiresAt > DateTime.Now)
            {
                return existingLease.IpAddress;
            }

            // Find available IP
            uint startIp = BitConverter.ToUInt32(IPAddress.Parse(_config.StartIp).GetAddressBytes().Reverse().ToArray(), 0);
            uint endIp = BitConverter.ToUInt32(IPAddress.Parse(_config.EndIp).GetAddressBytes().Reverse().ToArray(), 0);

            for (uint ip = startIp; ip <= endIp; ip++)
            {
                byte[] ipBytes = BitConverter.GetBytes(ip).Reverse().ToArray();
                string ipString = new IPAddress(ipBytes).ToString();

                if (!_leaseManager.IsIpAssigned(ipString) && await IsIpAvailableAsync(ipString))
                {
                    return new IPAddress(ipBytes);
                }
            }

            return null;
        }

        private async Task SendOfferAsync(byte[] requestData, byte[] clientMac, byte[] transactionId, string hostname)
        {
            IPAddress offeredIp = await GetAvailableIpAsync(clientMac);
            if (offeredIp == null)
            {
                _logger.Error("No IPs available in pool!");
                return;
            }

            byte[] response = BuildDhcpResponse(requestData, clientMac, transactionId,
                                               offeredIp, DhcpMessageType.Offer);

            await SendResponseAsync(response);
            _logger.Info($"Sent OFFER: {offeredIp} to {BitConverter.ToString(clientMac)}");
        }

        private async Task SendAckAsync(byte[] requestData, byte[] clientMac, byte[] transactionId, string hostname)
        {
            string macString = BitConverter.ToString(clientMac);
            IPAddress requestedIp = GetRequestedIp(requestData);
            IPAddress assignedIp = null;

            // Check if this is a renewal
            var existingLease = _leaseManager.GetLease(macString);
            if (existingLease != null && requestedIp != null &&
                existingLease.IpAddress.Equals(requestedIp))
            {
                // This is a renewal
                assignedIp = requestedIp;
                existingLease.ExpiresAt = DateTime.Now.AddSeconds(_config.LeaseDuration);
                existingLease.LastRenewed = DateTime.Now;
                _leaseManager.AddOrUpdateLease(existingLease);
                _logger.Info($"Renewed lease for {macString}: {assignedIp}");
            }
            else
            {
                // New assignment
                assignedIp = await GetAvailableIpAsync(clientMac);
                if (assignedIp == null)
                {
                    _logger.Error("No IPs available!");
                    return;
                }

                var lease = new DhcpLease
                {
                    MacAddress = clientMac,
                    IpAddress = assignedIp,
                    ExpiresAt = DateTime.Now.AddSeconds(_config.LeaseDuration),
                    Hostname = hostname,
                    LastRenewed = DateTime.Now,
                    IsReserved = false
                };
                _leaseManager.AddOrUpdateLease(lease);
                _logger.Info($"Assigned {assignedIp} to {macString}" +
                           (!string.IsNullOrEmpty(hostname) ? $" ({hostname})" : ""));
            }

            byte[] response = BuildDhcpResponse(requestData, clientMac, transactionId,
                                               assignedIp, DhcpMessageType.Ack);

            await SendResponseAsync(response);
            _logger.Info($"Sent ACK: {assignedIp}");
        }

        private void ReleaseLease(byte[] clientMac)
        {
            string macString = BitConverter.ToString(clientMac);
            var lease = _leaseManager.GetLease(macString);

            if (lease != null && !lease.IsReserved)
            {
                _leaseManager.RemoveLease(macString);
                _logger.Info($"Released lease: {macString} ({lease.IpAddress})");
            }
        }

        private void DeclineIp(byte[] data, byte[] clientMac)
        {
            IPAddress declinedIp = GetRequestedIp(data);
            if (declinedIp != null)
            {
                _leaseManager.DeclineIp(declinedIp.ToString());
                string macString = BitConverter.ToString(clientMac);
                _leaseManager.RemoveLease(macString);
            }
        }

        private byte[] BuildDhcpResponse(byte[] requestData, byte[] clientMac, byte[] transactionId,
                                        IPAddress offeredIp, DhcpMessageType messageType)
        {
            byte[] response = new byte[590];

            response[0] = 2;  // Boot reply
            response[1] = 1;  // Ethernet
            response[2] = 6;  // MAC length
            response[3] = 0;  // Hops

            Array.Copy(transactionId, 0, response, 4, 4);
            Array.Copy(requestData, 8, response, 8, 4); // Seconds and flags
            Array.Copy(offeredIp.GetAddressBytes(), 0, response, 16, 4); // Your IP
            Array.Copy(IPAddress.Parse(_config.ServerIp).GetAddressBytes(), 0, response, 20, 4); // Server IP

            // Check for relay agent (giaddr)
            byte[] giaddr = new byte[4];
            Array.Copy(requestData, 24, giaddr, 0, 4);
            if (!giaddr.All(b => b == 0))
            {
                Array.Copy(giaddr, 0, response, 24, 4);
            }

            Array.Copy(clientMac, 0, response, 28, 6);

            // Magic cookie
            response[236] = 99;
            response[237] = 130;
            response[238] = 83;
            response[239] = 99;

            int optionIndex = 240;

            // Message Type
            response[optionIndex++] = 53;
            response[optionIndex++] = 1;
            response[optionIndex++] = (byte)messageType;

            // Server Identifier
            response[optionIndex++] = 54;
            response[optionIndex++] = 4;
            Array.Copy(IPAddress.Parse(_config.ServerIp).GetAddressBytes(), 0, response, optionIndex, 4);
            optionIndex += 4;

            // Lease Time
            response[optionIndex++] = 51;
            response[optionIndex++] = 4;
            byte[] leaseBytes = BitConverter.GetBytes(_config.LeaseDuration).Reverse().ToArray();
            Array.Copy(leaseBytes, 0, response, optionIndex, 4);
            optionIndex += 4;

            // Renewal Time (T1) - 50% of lease
            response[optionIndex++] = 58;
            response[optionIndex++] = 4;
            byte[] t1Bytes = BitConverter.GetBytes(_config.LeaseDuration / 2).Reverse().ToArray();
            Array.Copy(t1Bytes, 0, response, optionIndex, 4);
            optionIndex += 4;

            // Rebinding Time (T2) - 87.5% of lease
            response[optionIndex++] = 59;
            response[optionIndex++] = 4;
            byte[] t2Bytes = BitConverter.GetBytes((_config.LeaseDuration * 7) / 8).Reverse().ToArray();
            Array.Copy(t2Bytes, 0, response, optionIndex, 4);
            optionIndex += 4;

            // Subnet Mask
            response[optionIndex++] = 1;
            response[optionIndex++] = 4;
            Array.Copy(IPAddress.Parse(_config.SubnetMask).GetAddressBytes(), 0, response, optionIndex, 4);
            optionIndex += 4;

            // Router
            response[optionIndex++] = 3;
            response[optionIndex++] = 4;
            Array.Copy(IPAddress.Parse(_config.Gateway).GetAddressBytes(), 0, response, optionIndex, 4);
            optionIndex += 4;

            // DNS Servers
            int dnsCount = string.IsNullOrEmpty(_config.SecondaryDns) ? 4 : 8;
            response[optionIndex++] = 6;
            response[optionIndex++] = (byte)dnsCount;
            Array.Copy(IPAddress.Parse(_config.DnsServer).GetAddressBytes(), 0, response, optionIndex, 4);
            optionIndex += 4;
            if (!string.IsNullOrEmpty(_config.SecondaryDns))
            {
                Array.Copy(IPAddress.Parse(_config.SecondaryDns).GetAddressBytes(), 0, response, optionIndex, 4);
                optionIndex += 4;
            }

            // Domain Name
            if (!string.IsNullOrEmpty(_config.DomainName))
            {
                byte[] domainBytes = System.Text.Encoding.ASCII.GetBytes(_config.DomainName);
                response[optionIndex++] = 15;
                response[optionIndex++] = (byte)domainBytes.Length;
                Array.Copy(domainBytes, 0, response, optionIndex, domainBytes.Length);
                optionIndex += domainBytes.Length;
            }

            // NTP Server
            if (!string.IsNullOrEmpty(_config.NtpServer))
            {
                response[optionIndex++] = 42;
                response[optionIndex++] = 4;
                Array.Copy(IPAddress.Parse(_config.NtpServer).GetAddressBytes(), 0, response, optionIndex, 4);
                optionIndex += 4;
            }

            // End option
            response[optionIndex] = 255;

            return response;
        }

        private async Task SendResponseAsync(byte[] response)
        {
            IPEndPoint broadcastEp = new IPEndPoint(IPAddress.Broadcast, 68);
            await _server.SendAsync(response, response.Length, broadcastEp);
        }

        public void Stop()
        {
            _running = false;
            _server?.Close();
            _logger.Info("DHCP Server stopped");
        }
    }
}
