using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text.Json;
using System.IO;
using DHCP_Server.Models;
using DHCP_Server.Logging;

namespace DHCP_Server.Leases
{
    public class LeaseManager
    {
        private readonly string _leaseFile = "DHCP_Leases.json";
        private readonly Logger _logger;
        private Dictionary<string, DhcpLease> _leases = new Dictionary<string, DhcpLease>();
        private HashSet<string> _declinedIps = new HashSet<string>();
        private Dictionary<string, DateTime> _declinedExpiry = new Dictionary<string, DateTime>();

        public LeaseManager(Logger logger)
        {
            _logger = logger;
            LoadLeases();
        }

        public void LoadLeases()
        {
            try
            {
                if (File.Exists(_leaseFile))
                {
                    string json = File.ReadAllText(_leaseFile);
                    var leaseList = JsonSerializer.Deserialize<List<LeaseData>>(json);

                    foreach (var lease in leaseList)
                    {
                        _leases[lease.Mac] = new DhcpLease
                        {
                            MacAddress = ConvertMacStringToBytes(lease.Mac),
                            IpAddress = IPAddress.Parse(lease.Ip),
                            ExpiresAt = lease.ExpiresAt,
                            Hostname = lease.Hostname,
                            LastRenewed = lease.LastRenewed,
                            IsReserved = lease.IsReserved
                        };
                    }
                    _logger.Info($"Loaded {_leases.Count} leases from disk");
                }
            }
            catch (Exception ex)
            {
                _logger.Error($"Failed to load leases: {ex.Message}");
            }
        }

        public void SaveLeases()
        {
            try
            {
                var leaseList = _leases.Values.Select(l => new LeaseData
                {
                    Mac = l.MacString,
                    Ip = l.IpAddress.ToString(),
                    ExpiresAt = l.ExpiresAt,
                    Hostname = l.Hostname,
                    LastRenewed = l.LastRenewed,
                    IsReserved = l.IsReserved
                }).ToList();

                var options = new JsonSerializerOptions { WriteIndented = true };
                string json = JsonSerializer.Serialize(leaseList, options);
                File.WriteAllText(_leaseFile, json);
            }
            catch (Exception ex)
            {
                _logger.Error($"Failed to save leases: {ex.Message}");
            }
        }

        public DhcpLease GetLease(string macString)
        {
            return _leases.ContainsKey(macString) ? _leases[macString] : null;
        }

        public void AddOrUpdateLease(DhcpLease lease)
        {
            string macString = lease.MacString;
            _leases[macString] = lease;
            SaveLeases();
        }

        public void RemoveLease(string macString)
        {
            if (_leases.ContainsKey(macString))
            {
                _leases.Remove(macString);
                SaveLeases();
            }
        }

        public bool IsIpAssigned(string ip)
        {
            return _leases.Values.Any(l => l.IpAddress.ToString() == ip && l.ExpiresAt > DateTime.Now);
        }

        public void DeclineIp(string ip)
        {
            _declinedIps.Add(ip);
            _declinedExpiry[ip] = DateTime.Now.AddMinutes(10);
            _logger.Warn($"IP {ip} declined, marking unavailable for 10 minutes");
        }

        public bool IsIpDeclined(string ip)
        {
            if (_declinedIps.Contains(ip))
            {
                if (_declinedExpiry[ip] > DateTime.Now)
                {
                    return true;
                }
                _declinedIps.Remove(ip);
                _declinedExpiry.Remove(ip);
            }
            return false;
        }

        public void CleanupExpiredLeases()
        {
            var expired = _leases.Where(l => !l.Value.IsReserved && l.Value.ExpiresAt < DateTime.Now)
                                 .Select(l => l.Key)
                                 .ToList();

            foreach (var mac in expired)
            {
                _logger.Info($"Lease expired for {mac} ({_leases[mac].IpAddress})");
                _leases.Remove(mac);
            }

            if (expired.Count > 0)
            {
                SaveLeases();
            }
        }

        private byte[] ConvertMacStringToBytes(string mac)
        {
            return mac.Split('-').Select(s => Convert.ToByte(s, 16)).ToArray();
        }

        private class LeaseData
        {
            public string Mac { get; set; }
            public string Ip { get; set; }
            public DateTime ExpiresAt { get; set; }
            public string Hostname { get; set; }
            public DateTime LastRenewed { get; set; }
            public bool IsReserved { get; set; }
        }
    }
}
