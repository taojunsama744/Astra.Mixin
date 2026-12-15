using Astra.Mixin;
using OpenRA;
using OpenRA.Graphics;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;
using System.Text.Json;

// Spent is the whole player's ledger. Other orders may be queued after the power plant.
[Mixin(typeof(ProductionItem), Id = "lab.power-payment")]
public static class PowerPayment
{
    public static int? Paid { get; private set; }

    [Inject(nameof(ProductionItem.Tick), At.Return, CaptureInstance = true)]
    public static void Observe(ProductionItem self, PlayerResources resources, CallbackRef callback)
    {
        if (Paid != null || self.Item != "powr" || !self.Done || self.RemainingCost != 0) return;
        Paid = self.TotalCost;
        Console.WriteLine("ASTRA_RECEIPT " + JsonSerializer.Serialize(new
        {
            tick = self.Queue.Actor.World.WorldTick, plantPaid = Paid, cash = resources.Cash, spent = resources.Spent
        }));
    }
}

// Only used by the scripted local run. All actions go through the game's order queue.
[Mixin(typeof(World), Id = "lab.client-test")]
public static class Scenario
{
    private static readonly bool Enabled = Environment.GetEnvironmentVariable("ASTRA_OPENRA_TEST") == "1";
    private static readonly CVec[] Sites = [new(4, 0), new(-3, 0), new(0, 4), new(0, -3),
        new(4, 2), new(-3, 2), new(2, 4), new(2, -3)];
    private static int lastTick = -1, calls, attempt;
    private static bool finished;
    private static Actor cameraTarget;

    // Edge scrolling can leave an unattended window looking at unexplored terrain.
    // Only the scripted test loads this hook. The interactive client keeps its normal camera.
    [Inject(nameof(World.TickRender), At.Head, CaptureInstance = true)]
    public static void FrameBase(World world, WorldRenderer renderer, CallbackRef callback)
    {
        if (Enabled && !finished && cameraTarget is { IsInWorld: true } actor && actor.World == world)
            renderer.Viewport.Center(actor.CenterPosition);
    }

    [Inject(nameof(World.Tick), At.Return, CaptureInstance = true)]
    public static void AfterTick(World world, CallbackRef callback)
    {
        if (!Enabled || finished) return;
        try
        {
            if (++calls > 800) throw new TimeoutException("The scenario did not finish.");
            if (world.Type != WorldType.Regular || world.LocalPlayer is not { } player) return;
            if (world.Map.Uid != "7e767f4aef4530b9a79842a240db60a6bd8d9e6c" ||
                world.Players.Count(p => p.Playable) != 1)
                throw new InvalidOperationException("This test needs A Path Beyond and one local player.");
            int tick = world.WorldTick;
            if (tick == lastTick) return;
            lastTick = tick;
            if (tick is not (1 or 25 or 65 or 150 or 260 or 375 or 400) &&
                !(tick >= 270 && tick < 370 && tick % 10 == 0)) return;

            var actors = world.Actors.Where(a => a.Owner == player).ToArray();
            var yard = actors.FirstOrDefault(a => a.Info.Name == "fact");
            cameraTarget = yard ?? actors.FirstOrDefault(a => a.Info.Name == "mcv");
            bool placed = actors.Any(a => a.Info.Name == "powr");
            if (tick == 25)
                world.IssueOrder(new Order("DeployTransform", actors.Single(a => a.Info.Name == "mcv"), false));
            if (tick == 65)
            {
                if (yard == null) throw new InvalidOperationException("The construction yard is missing.");
                world.IssueOrder(Order.StartProduction(player.PlayerActor, "powr", 1, false));
            }
            // Try nearby cells until the game accepts a placement. It validates terrain and range.
            if (tick >= 270 && tick < 370 && !placed && yard != null && PowerPayment.Paid != null && attempt < Sites.Length)
            {
                var cell = yard.Location + Sites[attempt++];
                world.IssueOrder(new Order("PlaceBuilding", player.PlayerActor, Target.FromCell(world, cell), false)
                {
                    TargetString = "powr", ExtraData = player.PlayerActor.ActorID, SuppressVisualFeedback = true
                });
            }
            if (tick is 1 or 65 or 150 or 260 or 375 or 400) Report(world, player, actors);
            if (tick == 375) Game.TakeScreenshot();
            if (tick == 400)
            {
                if (!placed || yard == null || world.IsGameOver || PowerPayment.Paid == null)
                    throw new InvalidOperationException("No completed payment and placement for the power plant.");
                finished = true;
                Console.WriteLine("ASTRA_CLIENT_OK");
                Game.Exit();
            }
        }
        catch (Exception e)
        {
            finished = true;
            Console.Error.WriteLine($"ASTRA_CLIENT_FAILED {e}");
            Game.Exit();
        }
    }

    private static void Report(World world, Player player, Actor[] actors)
    {
        // The game owns the load context of its rules. Read the live trait through its own type.
        var type = Game.ModData.ObjectCreator.FindType("PlayerResources");
        var wallet = typeof(Actor).GetMethod("Trait").MakeGenericMethod(type).Invoke(player.PlayerActor, null);
        int Read(string field) => (int)type.GetField(field).GetValue(wallet);
        Console.WriteLine("ASTRA_CLIENT " + JsonSerializer.Serialize(new
        {
            tick = world.WorldTick, frame = Game.RenderFrame, map = world.Map.Title, uid = world.Map.Uid,
            player = player.InternalName, cash = Read("Cash"), spent = Read("Spent"), plantPaid = PowerPayment.Paid,
            actors = actors.Select(a => a.Info.Name).ToArray(), ended = world.IsGameOver
        }));
        if (world.WorldTick == 400)
            Console.WriteLine($"Power plant cost {PowerPayment.Paid}. Total spent {Read("Spent")}. Remaining cash {Read("Cash")}.");
    }
}
