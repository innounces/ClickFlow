using System.Diagnostics;

namespace ClickFlow.Tests;

public static class TestRunner
{
    private static int _passed;
    private static int _failed;
    private static readonly List<string> Failures = new();

    public static void Run(string name, Action test)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            test();
            _passed++;
            Console.WriteLine($"  PASS  {name} ({sw.ElapsedMilliseconds} ms)");
        }
        catch (Exception ex)
        {
            _failed++;
            Failures.Add(name + ": " + ex.Message);
            Console.WriteLine($"  FAIL  {name} ({sw.ElapsedMilliseconds} ms)");
            Console.WriteLine($"        {ex.GetType().Name}: {ex.Message}");
        }
    }

    public static int Summary()
    {
        Console.WriteLine();
        Console.WriteLine($"Total: {_passed + _failed}, passed: {_passed}, failed: {_failed}");
        if (_failed > 0)
        {
            Console.WriteLine("Failures:");
            foreach (var f in Failures) Console.WriteLine("  - " + f);
        }
        return _failed == 0 ? 0 : 1;
    }
}

public static class Assert
{
    public static void True(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    public static void False(bool condition, string message) => True(!condition, message);

    public static void Equal<T>(T expected, T actual, string message = "")
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new Exception($"{message} 期望 {expected}，实际 {actual}");
    }

    public static void InRange(double actual, double min, double max, string message)
    {
        if (double.IsNaN(actual) || actual < min || actual > max)
            throw new Exception($"{message} 期望范围 [{min}, {max}]，实际 {actual:0.###}");
    }

    public static T Throws<T>(Action action, string message) where T : Exception
    {
        try
        {
            action();
        }
        catch (T ex)
        {
            return ex;
        }
        catch (Exception ex)
        {
            throw new Exception($"{message} 期望抛出 {typeof(T).Name}，实际抛出 {ex.GetType().Name}: {ex.Message}");
        }
        throw new Exception($"{message} 期望抛出 {typeof(T).Name}，但未抛出异常");
    }

    public static bool WaitUntil(Func<bool> condition, int timeoutMs)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            if (condition()) return true;
            Thread.Sleep(1);
        }
        return condition();
    }
}
