using IisOps.Core;
using IisOps.Probe;

if (args.Contains("-h") || args.Contains("--help") || args.Contains("/?"))
{
    Console.WriteLine("IisOps.Probe 读取本机 IIS，并把结果写入程序旁边的 logs 目录。");
    Console.WriteLine("不接受采集参数。硬性失败时退出码不为 0，并且失败原因会写入日志。");
    return 0;
}

if (args.Length > 0)
{
    Console.Error.WriteLine("IisOps.Probe 不接受参数。运行 IisOps.Probe --help 查看说明。");
    return IisErrorCodes.Unexpected;
}

try
{
    var logDirectory = Path.Combine(AppContext.BaseDirectory, "logs");
    using var log = new FileLog(logDirectory);
    return ProbeApp.Run(log, Console.Out);
}
catch (Exception ex)
{
    Console.Error.WriteLine("探测程序无法完成，日志可能没有写全。");
    Console.Error.WriteLine(ex.GetType().FullName);
    Console.Error.WriteLine($"0x{ex.HResult:X8}");
    return IisErrorCodes.Unexpected;
}
