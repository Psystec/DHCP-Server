using System;
using System.Net;
using System.Text.Json.Serialization;

namespace DHCP_Server.Models
{
    public class DhcpLease
    {
        public byte[] MacAddress { get; set; }
        public IPAddress IpAddress { get; set; }
        public DateTime ExpiresAt { get; set; }
        public string Hostname { get; set; }
        public DateTime LastRenewed { get; set; }
        public bool IsReserved { get; set; }

        [JsonIgnore]
        public string MacString => BitConverter.ToString(MacAddress);
    }
}
