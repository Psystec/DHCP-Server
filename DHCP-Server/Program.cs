using System;
using System.Collections.Generic;
using System.Net.Sockets;
using System.Threading.Tasks;
using System.IO;
using System.Text.Json;
using DHCP_Server.Config;
using DHCP_Server.Server;

namespace DHCP_Server
{
    class Program
    {
        static async Task Main(string[] args)
        {
            Console.WriteLine("=== Advanced DHCP Server by Psystec ===");
            Console.WriteLine("https://github.com/Psystec/DHCP-Server\n");


            var config = Config.ConfigLoader.Load();

            try
            {
                var server = new DhcpServer(config);
                await server.StartAsync();
            }
            catch (SocketException ex)
            {
                Console.WriteLine($"\nError: {ex.Message}");
                Console.WriteLine("Make sure you're running as Administrator/root and port 67 is available!");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"\nUnexpected error: {ex.Message}");
                Console.WriteLine(ex.StackTrace);
            }
        }
    }
}
