using SubtitleDisplay.Network;
using System.Net;
internal sealed class FakeNetwork : INetwork
{
    public static FakeNetwork Read(string directory) => System.Text.Json.JsonSerializer.Deserialize<FakeNetwork>(
        System.IO.File.ReadAllText(System.IO.Path.Combine(directory, "fake.json")), new System.Text.Json.JsonSerializerOptions { IncludeFields = true })!;
    public Rule Result = Rule.Missing;
    public bool Up = true, Private = true;
    public int Lists, Inspections, Waiting;
    [System.Text.Json.Serialization.JsonIgnore] public ManualResetEventSlim? Hold;     // List does not answer until this is set
    public IPAddress IP = IPAddress.Parse("192.168.1.5");
    public Adapter[] List()
    {
        Interlocked.Increment(ref Lists);
        if (Hold is { } hold) { Interlocked.Increment(ref Waiting); hold.Wait(5000); }
        return Up ? new[] { new Adapter("A", "Ethernet", IP, 24, Private) } : Array.Empty<Adapter>();
    }
    public Rule Inspect(int port) { Interlocked.Increment(ref Inspections); return Result; }
    public Task Run(string cmd) { Result = cmd.Contains("delete rule") ? Rule.Missing : Rule.Ready; return Task.CompletedTask; }
}
