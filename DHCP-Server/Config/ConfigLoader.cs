using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace DHCP_Server.Config
{
    public static class ConfigLoader
    {
        public static DhcpConfig Load(string configFile = "DHCP_Config.json")
        {
            DhcpConfig config = null;

            if (File.Exists(configFile))
            {
                try
                {
                    var json = File.ReadAllText(configFile);
                    var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
                    config = JsonSerializer.Deserialize<DhcpConfig>(json, options);
                    Console.WriteLine($"Loaded configuration from {configFile}");
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"Failed to parse {configFile}: {ex.Message}");
                    config = null;
                }
            }

            if (config == null)
            {
                config = new DhcpConfig
                {
                    ServerIp = "192.168.2.1",
                    SubnetMask = "255.255.255.0",
                    Gateway = "192.168.2.1",
                    DnsServer = "192.168.2.1",
                    SecondaryDns = "8.8.8.8",
                    StartIp = "192.168.2.100",
                    EndIp = "192.168.2.200",
                    LeaseDuration = 3600,
                    DomainName = "local.net",
                    NtpServer = string.Empty,
                    Reservations = new Dictionary<string, string>()
                };

                try
                {
                    var writeOptions = new JsonSerializerOptions { PropertyNameCaseInsensitive = true, WriteIndented = true };
                    string sConfig = JsonSerializer.Serialize(config, writeOptions);
                    File.WriteAllText(configFile, sConfig);
                    Console.WriteLine($"No Config file detected, wrote default configuration to {configFile}");
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"Failed to write default configuration to {configFile}: {ex.Message}");
                }
            }

            return config;
        }
    }
}
