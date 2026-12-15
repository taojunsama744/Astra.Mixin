using System.Reflection;
using System.Text.Json;
using OpenRA;
using OpenRA.Network;
using OpenRA.Primitives;

// This executable is only the offline driver. Do not link the file-loaded gameplay
// assembly into the default context: OpenRA's ObjectCreator owns its runtime type.
try
{
    Scenario.Play(args.Contains("--json"));
    Environment.Exit(0);
}
catch (Exception error)
{
    Console.Error.WriteLine(error);
    Environment.Exit(1);
}

internal static class Scenario
{
    public static void Play(bool json)
    {
        // A generated Mod.csproj launches with the original entry folder as its working directory.
        string game = Environment.GetEnvironmentVariable("OPENRA_DIR") ?? Path.GetFullPath("../../../../Game");
        string mapFile = Path.Combine(game, "mods/ra/maps/a-path-beyond.oramap");
        if (!File.Exists(mapFile)) throw new FileNotFoundException("Missing the original OpenRA map.", mapFile);
        Platform.OverrideEngineDir(Path.GetFullPath(game));
        Platform.OverrideSupportDir(Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "Support")).FullName);
        foreach (string channel in new[] { "perf", "debug", "sound", "server", "network", "sync", "settings", "client", "lua", "geoip", "nat" })
            Log.AddChannel(channel, null, false);
        Game.InitializeSettings(Arguments.Empty);
        Game.Sound = new Sound(DispatchProxy.Create<IPlatform, SilentPlatform>(), Game.Settings.Sound);
        var mods = new InstalledMods([Path.Combine(game, "mods")], []);
        using var mod = Game.ModData = new ModData(mods["ra"], mods);
        using var orders = new OrderManager(new EchoConnection());
        const BindingFlags hidden = BindingFlags.NonPublic | BindingFlags.Public;
        typeof(Game).GetField("OrderManager", hidden | BindingFlags.Static).SetValue(null, orders);
        var lobby = orders.LobbyInfo;
        lobby.GlobalSettings.RandomSeed = 204;
        using var map = mod.PrepareMap(mapFile);
        OpenRA.Widgets.ChromeMetrics.Initialize(mod);
        Game.Sound.DisableAllSounds = true;
        Game.Sound.Initialize(mod.SoundLoaders, map);
        lobby.GlobalSettings.Map = map.Uid;
        foreach (var (key, definition) in new MapPlayers(map.PlayerDefinitions).Players.Where(p => p.Value.Playable))
        {
            lobby.Slots[key] = new Session.Slot { PlayerReference = key };
            if (lobby.Clients.Count == 0)
                lobby.Clients.Add(new Session.Client { Name = "Astra", Index = 1, Slot = definition.Name,
                    Faction = "england", Color = Color.FromArgb(79, 162, 221), SpawnPoint = 1, IsAdmin = true });
        }

        var world = (World)Activator.CreateInstance(typeof(World), hidden | BindingFlags.Instance, null,
            [mapFile, mod, orders, WorldType.Regular], null);
        orders.World = world;
        var player = world.Players.First(p => p.Playable);
        var kind = mod.ObjectCreator.FindType("PlayerResources");
        var wallet = typeof(Actor).GetMethod("Trait").MakeGenericMethod(kind).Invoke(player.PlayerActor, null);
        int Read(string field) => (int)kind.GetField(field).GetValue(wallet);
        var info = kind.GetField("Info").GetValue(wallet);
        var prices = (Dictionary<string, int>)info.GetType().GetField("ResourceValues").GetValue(info);
        object Apply(string method, int amount) => kind.GetMethod(method).Invoke(wallet, [amount]);
        object Snapshot() => new { tick = world.WorldTick, cash = Read("Cash"), stored = Read("Resources"),
            earned = Read("Earned"), capacity = Read("ResourceCapacity") };
        for (int i = 0; i < 3; i++) world.Tick();
        object start = Snapshot();
        var silo = world.CreateActor("silo", new TypeDictionary
            { new OwnerInit(player), new LocationInit(new CPos(55, 55)) });
        int size = Read("ResourceCapacity");
        Apply("GiveResources", checked(40 * prices["Ore"]));
        world.Tick();
        int first = Read("Resources");
        object ore = Snapshot();
        Apply("GiveResources", checked(20 * prices["Gems"]));
        world.Tick();
        int second = Read("Resources");
        object gems = Snapshot();
        if (!(bool)Apply("TakeResources", 500)) throw new InvalidOperationException("Withdrawal failed.");
        world.Tick();
        int remaining = Read("Resources");
        object spent = Snapshot();
        world.Remove(silo);
        world.Tick();
        object removed = Snapshot();
        if (json)
            Console.WriteLine(JsonSerializer.Serialize(new { version = mod.Manifest.Metadata.Version, map = map.Title,
                uid = map.Uid, rules = map.Rules.Actors.Count, player = player.InternalName, silo = silo.Info.Name,
                orePrice = prices["Ore"], gemPrice = prices["Gems"], start, size, ore, gems, spent, removed }));
        else
            Console.WriteLine($"{map.Title} · {player.InternalName}   仓库容量 {size}   入库 {first} -> {second}   取出 500 后库存 {remaining}   拆除后容量 {Read("ResourceCapacity")}");
    }
}

public class SilentPlatform : DispatchProxy
{
    protected override object Invoke(MethodInfo member, object[] args)
    {
        if (member.ReturnType == typeof(ISoundEngine)) return Create<ISoundEngine, SilentPlatform>();
        if (member.ReturnType == typeof(void)) return null;
        if (member.ReturnType.IsValueType) return Activator.CreateInstance(member.ReturnType);
        throw new NotSupportedException(member.Name);
    }
}
