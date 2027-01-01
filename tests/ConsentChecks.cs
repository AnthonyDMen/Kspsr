// Run against the built DLL with Mono. No server, game process or account required.
using System;
using System.Reflection;
using Kspsr.KspMod;

internal static class ConsentChecks
{
    private static readonly Type Client = typeof(RankedApiClient);
    private const string Origin = "https://test.invalid";
    private static void Call(string name, params object[] args)
    {
        Client.GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, args);
    }

    private static void Expect(RankedApiClient client, string path, bool expected)
    {
        var actual = (bool)Client.GetMethod("Permitted", BindingFlags.Instance | BindingFlags.NonPublic)
            .Invoke(client, new object[] { path });
        if (actual != expected) throw new Exception("Wrong privacy decision for " + path);
    }

    public static void Main()
    {
        // These clients never open a Unity connection. Keep Unity's native
        // request disposal out of this standalone managed test.
        var source = new RankedApiClient(Origin);
        var other = new RankedApiClient("https://other.invalid");
        Expect(source, "/api/v1/account/me", false);
        Expect(source, "/api/v1/health/ready", false);
        Call("Allow", Origin);
        Expect(source, "/api/v1/health/ready", true);
        Expect(source, "/api/v1/attempts/test/discard", false);
        Expect(other, "/api/v1/account/me", false);
        Call("Confirm", "https://other.invalid");
        Expect(source, "/api/v1/challenges", false);
        Call("Confirm", Origin);
        Expect(source, "/api/v1/challenges", true);
        Expect(source, "/api/v1/attempts/test/discard", true);
        Expect(other, "/api/v1/challenges", false);
        Call("StopSharing");
        Expect(source, "/api/v1/health/ready", false);
        Expect(source, "/api/v1/account/me", false);
        Expect(source, "/api/v1/attempts/test/discard", false);
        Console.WriteLine("12 network consent checks passed.");
    }
}
