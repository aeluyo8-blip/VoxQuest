using System.Reflection;
using QuestDub.Tests;
using Xunit;

var inst = new DialogueMatcherTests();
int passed = 0, failed = 0;
foreach (var m in typeof(DialogueMatcherTests).GetMethods().Where(m => m.GetCustomAttribute<FactAttribute>() is not null))
{
    try { m.Invoke(inst, null); Console.WriteLine($"[PASS] {m.Name}"); passed++; }
    catch (TargetInvocationException ex) { Console.WriteLine($"[FAIL] {m.Name}: {ex.InnerException?.Message}"); failed++; }
}
Console.WriteLine($"Summary: {passed} passed, {failed} failed.");
Environment.Exit(failed > 0 ? 1 : 0);
