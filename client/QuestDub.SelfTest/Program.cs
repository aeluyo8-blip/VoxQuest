using System.Reflection;
using QuestDub.Tests;
using Xunit;

var testTypes = new[] { typeof(DialogueMatcherTests), typeof(WorkshopReviewTests), typeof(WindowFilteringTests) };
int passed = 0, failed = 0;
foreach (var t in testTypes)
{
    foreach (var m in t.GetMethods().Where(m => m.GetCustomAttribute<FactAttribute>() is not null))
    {
        var inst = Activator.CreateInstance(t)!;
        try
        {
            m.Invoke(inst, null);
            Console.WriteLine($"[PASS] {t.Name}.{m.Name}");
            passed++;
        }
        catch (TargetInvocationException ex)
        {
            Console.WriteLine($"[FAIL] {t.Name}.{m.Name}: {ex.InnerException?.Message}");
            failed++;
        }
        finally
        {
            if (inst is IDisposable d) d.Dispose();
        }
    }
}
Console.WriteLine($"Summary: {passed} passed, {failed} failed.");
Environment.Exit(failed > 0 ? 1 : 0);
