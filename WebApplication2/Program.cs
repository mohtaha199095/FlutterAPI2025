using DocumentFormat.OpenXml.Office2016.Drawing.ChartDrawing;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Hosting;
using System;
using System.Linq;
using WebApplication2.cls;

namespace WebApplication2
{
    public class Program
    {
        public static void Main(string[] args)
        {
            if (args.Length > 0 && string.Equals(args[0], "secrets", StringComparison.OrdinalIgnoreCase))
            {
                Environment.ExitCode = clsConfigSecrets.RunCli(args.Skip(1).ToArray());
                return;
            }

            CreateHostBuilder(args).Build().Run();


 
        }

        public static IHostBuilder CreateHostBuilder(string[] args) =>
            Host.CreateDefaultBuilder(args)
                .ConfigureAppConfiguration((_, config) => config.AddDecryptedSecrets())
                .ConfigureWebHostDefaults(webBuilder =>
                {
                    webBuilder.ConfigureKestrel(options =>
                    {
                        options.Limits.MaxRequestBodySize = 500 * 1024 * 1024;
                    }); 
                   
                    webBuilder.UseStartup<Startup>();
                });
    }
}
