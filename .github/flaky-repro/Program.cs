using System.Diagnostics;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

// usage: Repro <client|transport> <iterations> <parallel> [maxJitterMicroseconds]
// client:    the CreateAsync_StdErrCallbackThrows_DoesNotCrashProcess scenario (McpClient.CreateAsync).
// transport: StdioClientTransport.ConnectAsync, an optional random delay, one SendMessageAsync, DisposeAsync.
// Any attempt not finished within 20 s counts as a hang.
string mode = args[0];
int iterations = int.Parse(args[1]);
int parallel = int.Parse(args[2]);
int jitterUs = args.Length > 3 ? int.Parse(args[3]) : 2000;
var deadline = TimeSpan.FromSeconds(20);

int done = 0, hangs = 0, wrong = 0;
var outcomes = new System.Collections.Concurrent.ConcurrentDictionary<string, int>();
var sw = Stopwatch.StartNew();
await Parallel.ForEachAsync(Enumerable.Range(0, iterations), new ParallelOptions { MaxDegreeOfParallelism = parallel }, async (i, _) =>
{
    var transport = new StdioClientTransport(new()
    {
        Command = "sh",
        Arguments = ["-c", "echo fail >&2; exit 1"],
        StandardErrorLines = _ => throw new InvalidOperationException("boom"),
    });

    Task attempt = mode == "client"
        ? Task.Run(() => McpClient.CreateAsync(transport))
        : Task.Run(async () =>
        {
            var session = await transport.ConnectAsync();
            await using (session)
            {
                var spin = Stopwatch.StartNew();
                double waitUs = Random.Shared.Next(0, jitterUs + 1);
                while (spin.Elapsed.TotalMicroseconds < waitUs) { }
                await session.SendMessageAsync(new JsonRpcRequest { Id = new RequestId(1), Method = "ping" });
            }
        });

    if (await Task.WhenAny(attempt, Task.Delay(deadline)) != attempt)
    {
        Interlocked.Increment(ref hangs);
        Console.WriteLine($"[{i}] HANG: not finished after {deadline.TotalSeconds}s");
        return;
    }

    try { await attempt; outcomes.AddOrUpdate("success", 1, (_, n) => n + 1); }
    catch (Exception e)
    {
        string key = e.GetType().Name + ": " + e.Message.Split('\n')[0].Trim();
        outcomes.AddOrUpdate(key, 1, (_, n) => n + 1);
        if (mode == "client" && e is not IOException) Interlocked.Increment(ref wrong);
    }
    Interlocked.Increment(ref done);
});

Console.WriteLine($"mode={mode} iterations={iterations} parallel={parallel} jitterUs={jitterUs} cpus={Environment.ProcessorCount} completed={done} hangs={hangs} wrong={wrong} total={sw.Elapsed.TotalSeconds:F1}s");
foreach (var kv in outcomes.OrderByDescending(k => k.Value)) Console.WriteLine($"  {kv.Value,7}  {kv.Key}");
Environment.Exit(hangs > 0 ? 2 : 0);
