using System.Collections.Generic;

namespace DHCP_Server.Config
{
    public class DhcpConfig
    {
        public string ServerIp { get; set; }
        public string SubnetMask { get; set; }
        public string Gateway { get; set; }
        public string DnsServer { get; set; }
        public string SecondaryDns { get; set; }
        public string StartIp { get; set; }
        public string EndIp { get; set; }
        public int LeaseDuration { get; set; } = 3600;
        public string DomainName { get; set; }
        public string NtpServer { get; set; }
        public Dictionary<string, string> Reservations { get; set; } = new Dictionary<string, string>();
    }
}
