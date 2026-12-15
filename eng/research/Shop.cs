using System;

public static class Shop
{
    private static int count;
    public static int Tick() => ++count;

    public static int Quote(int units) =>
#if MOVED
        5 + units * 5;
#elif AMBIGUOUS
        units * 5 + units * 5;
#elif BRANCH
        units < 0 ? 5 : units * 5;
#elif OTHER
        units + 5;
#else
        units * 5 + 5;
#endif

    public static int Main()
    {
        try
        {
            Console.WriteLine($"runtime={Environment.Version} quote={Quote(2)} tick={Tick()}");
            return 0;
        }
        catch (Exception e)
        {
            Console.WriteLine($"runtime={Environment.Version} error={e.GetType().FullName} {e.Message}");
            return 72;
        }
    }
}
