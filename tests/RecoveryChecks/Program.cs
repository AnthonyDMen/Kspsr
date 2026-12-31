using System;
using System.IO;
using Newtonsoft.Json;
using Kspsr.KspMod;

namespace UnityEngine { public static class Debug { public static void LogWarning(string text) { } } }
namespace Kspsr.KspMod
{
    internal static class WireJson
    {
        internal static string ToJson(object value) { return JsonConvert.SerializeObject(value); }
        internal static T FromJson<T>(string value)
        {
            try { return JsonConvert.DeserializeObject<T>(value); }
            catch (JsonException e) { throw new FormatException("Invalid JSON", e); }
        }
    }
}
internal static class Program
{
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
    private static void Main()
    {
        var root = Path.Combine(Path.GetTempPath(), "kspsr-recovery-test-" + Guid.NewGuid().ToString("N"));
        var active = Path.Combine(root, "active"); var pending = Path.Combine(root, "pending");
        try
        {
            var item = new PendingDiscard { attemptId = Guid.NewGuid().ToString(), runId = Guid.NewGuid().ToString(), credential = new string('a', 64), apiUrl = "https://example.test" };
            DiscardOutbox.Save(active, item);
            var original = Path.Combine(active, item.attemptId + ".json");
            Check(File.Exists(original), "issued attempt must be durable before play");
            File.WriteAllText(Path.Combine(active, "malformed.json"), "{");
            DiscardOutbox.Recover(active, pending);
            var recovered = Path.Combine(pending, item.attemptId + ".json");
            Check(!File.Exists(original) && File.Exists(recovered), "restart must queue a discard");
            Check(DiscardOutbox.Load(pending, recovered).credential == item.credential, "recovered capability must match");
            Check(File.Exists(Path.Combine(active, "malformed.json")), "invalid record must be preserved");
            var blocked = Path.Combine(root, "blocked");
            File.WriteAllText(blocked, "not a directory");
            DiscardOutbox.Save(active, item);
            DiscardOutbox.Recover(active, blocked);
            Check(File.Exists(original), "failed outbox write must retain the active record");
            DiscardOutbox.Recover(active, pending);
            Check(File.Exists(recovered) && !File.Exists(original), "recovery must be safe when retried");
            DiscardOutbox.Save(active, item);
            DiscardOutbox.Forget(active, item.attemptId);
            Check(!File.Exists(original), "confirmed acceptance must clear the active record");
            Console.WriteLine("PASS: solo attempt recovery, retry and acceptance cleanup");
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
}
