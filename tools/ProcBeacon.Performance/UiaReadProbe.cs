using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Automation;

namespace ProcBeacon.Performance;

// Opt-in performance probe, restricted to a specified ProcBeacon process.
// No input injection, focus/activation, scrolling, Invoke/Selection/Realize
// patterns, screenshots, desktop-wide enumeration, or saving UI text.
internal static class UiaReadProbe
{
    internal static int Run(int processId, int seconds, string output)
    {
        using var target = Process.GetProcessById(processId);
        if (!string.Equals(target.ProcessName, "ProcBeacon.App", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Only ProcBeacon.App is allowed.");
        IntPtr handle = target.MainWindowHandle;
        if (handle == IntPtr.Zero) throw new InvalidOperationException("The selected ProcBeacon process has no main window.");
        int result = 0;
        var thread = new Thread(() =>
        {
            var measurements = new List<object>();
            long structureEvents = 0, propertyEvents = 0;
            StructureChangedEventHandler structureHandler = (_, _) => Interlocked.Increment(ref structureEvents);
            AutomationPropertyChangedEventHandler propertyHandler = (_, _) => Interlocked.Increment(ref propertyEvents);
            AutomationElement? root = null;
            var clock = Stopwatch.StartNew();
            try
            {
                root = AutomationElement.FromHandle(handle);
                if (root.Current.ProcessId != processId) throw new InvalidOperationException("Window identity changed.");
                Automation.AddStructureChangedEventHandler(root, TreeScope.Subtree, structureHandler);
                Automation.AddAutomationPropertyChangedEventHandler(root, TreeScope.Subtree, propertyHandler, AutomationElement.NameProperty);
                while (clock.Elapsed.TotalSeconds < seconds && !target.HasExited)
                {
                    var query = Stopwatch.StartNew();
                    var elements = root.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ProcessIdProperty, processId));
                    int reads = 0, unavailable = 0;
                    foreach (AutomationElement element in elements)
                    {
                        if (reads + unavailable >= 10000) break;
                        try { _ = element.GetCurrentPropertyValue(AutomationElement.NameProperty, true); reads++; }
                        catch (ElementNotAvailableException) { unavailable++; }
                    }
                    measurements.Add(new { ElapsedSeconds = clock.Elapsed.TotalSeconds, Nodes = elements.Count, Reads = reads, Unavailable = unavailable, QueryMs = query.Elapsed.TotalMilliseconds });
                    Thread.Sleep(2000); // Same query cadence throughout; no UI writes.
                }
            }
            catch (Exception error) { Console.Error.WriteLine(error.GetType().Name); result = 1; }
            finally
            {
                if (root is not null)
                {
                    try
                    {
                        Automation.RemoveStructureChangedEventHandler(root, structureHandler);
                        Automation.RemoveAutomationPropertyChangedEventHandler(root, propertyHandler);
                    }
                    catch (Exception error) when (error is ElementNotAvailableException or InvalidOperationException or COMException)
                    { Console.Error.WriteLine(error.GetType().Name); result = 1; }
                }
                File.WriteAllText(output, JsonSerializer.Serialize(new
                {
                    Scenario = "uia-client", ReadOnly = true, SavedUiText = false,
                    DurationSeconds = clock.Elapsed.TotalSeconds, StructureEvents = structureEvents,
                    PropertyEvents = propertyEvents, Result = result, Queries = measurements
                }, new JsonSerializerOptions { WriteIndented = true }));
            }
        });
        thread.SetApartmentState(ApartmentState.MTA);
        thread.Start();
        thread.Join();
        return result;
    }
}
