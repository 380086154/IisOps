using System.Diagnostics;
using System.Globalization;
using IisOps.Core;
using IisOps.Infrastructure;

namespace IisOps.Probe;

internal static class ProbeApp
{
    public static int Run(FileLog log, TextWriter output)
    {
        StartupLog.Write(log, ProbeInfo.ProductVersion());
        var watch = Stopwatch.StartNew();
        log.Write("Information", "Collection", "开始");
        var provider = new IisStatusProvider(log);
        try
        {
            var snapshot = provider.GetSnapshotAsync().GetAwaiter().GetResult();
            watch.Stop();
            //SnapshotLog.Write(log, snapshot);
            log.Write("Information", "Collection", End(watch, provider.Source));
            WriteSummary(output, snapshot, null, log.CurrentPath);
            return IisErrorCodes.Success;
        }
        catch (IisCollectionException ex)
        {
            watch.Stop();
            if (ex.Partial is not null)
            {
                //SnapshotLog.Write(log, ex.Partial);
            }

            log.Write("Error", "Collection", $"硬性失败 {ex.Failure.Code}");
            if (ex.InnerException is not null)
            {
                log.WriteException(ex.InnerException);
            }

            log.Write("Information", "Collection", End(watch, provider.Source));
            WriteSummary(output, ex.Partial, ex.Failure, log.CurrentPath);
            return ex.Failure.ExitCode;
        }
        catch (Exception ex)
        {
            watch.Stop();
            var failure = FailureClassification.Classify(ex);
            log.Write("Error", "Collection", $"硬性失败 {failure.Code}");
            log.WriteException(ex);
            log.Write("Information", "Collection", End(watch, provider.Source));
            WriteSummary(output, null, failure, log.CurrentPath);
            return failure.ExitCode;
        }
    }

    private static string End(Stopwatch watch, string source)
    {
        var elapsed = watch.ElapsedMilliseconds.ToString(CultureInfo.InvariantCulture);
        return $"结束 耗时毫秒={elapsed} 来源={source}";
    }

    private static void WriteSummary(TextWriter output, IisSnapshot? snapshot, IisFailure? failure, string? logPath)
    {
        if (failure is { } hardFailure)
        {
            output.WriteLine(hardFailure.Message);
            output.WriteLine($"错误码：{hardFailure.Code}");
        }
        else
        {
            output.WriteLine("采集完成。");
        }

        output.WriteLine($"站点数：{(snapshot?.Sites.Count ?? 0).ToString(CultureInfo.InvariantCulture)}");
        output.WriteLine($"应用程序池数：{(snapshot?.ApplicationPools.Count ?? 0).ToString(CultureInfo.InvariantCulture)}");
        output.WriteLine($"警告数：{(snapshot?.Warnings.Count ?? 0).ToString(CultureInfo.InvariantCulture)}");
        output.WriteLine($"日志：{logPath}");
    }
}
