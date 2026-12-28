// Le nom du récepteur (-n) choisit le comportement : "crash" s'arrête seul, "tetu" ignore Ctrl+C.
var name = args[Array.IndexOf(args, "-n") + 1];
if (name == "crash") return 3;

using var stop = new ManualResetEventSlim();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    if (name != "tetu") stop.Set();
};
Console.WriteLine("Accepted IPv4 client on socket 42, port 5000");
Console.WriteLine("connection request from iPhone de Test (iPhone12,1) with deviceID = AA:BB:CC:DD:EE:FF");
stop.Wait();
Console.WriteLine("Stopping RAOP Server...");
return 0;
