using Hiemdall_bridge;
using Hiemdall_bridge.Interface;
using Serilog;
using SQLitePCL;
using WorkerService1;
using WorkerService1.Data; 
using WorkerService1.Interface;


Batteries_V2.Init();
var builder = Host.CreateDefaultBuilder(args)
    .UseWindowsService()
    .ConfigureServices((hostContext, services) =>
    {
        services.AddHostedService<Worker>();
        services.AddSingleton<IOpcClient, OPCUA>();
        services.AddSingleton<ITcpClient, TCPIP>();
        services.AddSingleton<IBusinessLayer, BusinessLayer>();
        services.AddSingleton<IDbLayer, dbLayer>();
        services.Configure<AppSettings>(
        hostContext.Configuration.GetSection("AppSettings"));
    });
builder.Build().Run();