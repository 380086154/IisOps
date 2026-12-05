namespace IisOps.Core;

/// <summary>单进程雪花编号。高位是时间，低位是序号，结果始终是正的 long。</summary>
public static class Snowflake
{
    private static readonly Lock Gate = new();
    private static long _last;
    private static int _sequence;

    public static long Next()
    {
        lock (Gate)
        {
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            if (now == _last)
            {
                _sequence = (_sequence + 1) & 0xFFF;
                if (_sequence == 0)
                {
                    while (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() <= _last)
                    {
                        Thread.SpinWait(20);
                    }

                    now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                }
            }
            else
            {
                _sequence = 0;
            }

            _last = now;
            return (now << 12) | (uint)_sequence;
        }
    }
}
