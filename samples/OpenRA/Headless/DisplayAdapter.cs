using Astra.Mixin;
using OpenRA;
using OpenRA.FileSystem;
using OpenRA.Traits;

// All four scenarios use exactly the same test adapter. Only display and map startup change.
// The game still parses its own map package, rules, actor definitions and terrain metadata.
[Mixin(typeof(ModData), Id = "lab.map")]
public static class MapAdapter
{
    [Inject(nameof(ModData.PrepareMap), At.Head, Cancellable = true, CaptureInstance = true)]
    public static void Open(ModData mod, string map, CallbackInfo<Map> result)
    {
        var stream = File.OpenRead(map);
        if (!new ZipFileLoader().TryParsePackage(stream, map, mod.ModFiles, out var package))
        {
            stream.Dispose();
            throw new InvalidDataException(map);
        }
        result.CancelWith(new Map(mod, package));
    }
}

[Mixin(typeof(ActorInfo), Id = "lab.display")]
public static class DisplayAdapter
{
    // The portable release does not ship the separate graphics pack. Keep the
    // simulation traits, including storage notifications, player resources and power.
    [ModifyReturnValue(nameof(ActorInfo.TraitsInConstructOrder))]
    public static IEnumerable<TraitInfo> WithoutDisplay(IEnumerable<TraitInfo> traits)
        => traits.Where(t => t.GetType().Name is not (
            "MenuPostProcessEffectInfo" or "ChronoshiftPostProcessEffectInfo" or "FlashPostProcessEffectInfo" or
            "TerrainRendererInfo" or "ShroudRendererInfo" or "ResourceRendererInfo" or "ChronoVortexRendererInfo" or
            "PathFinderOverlayInfo" or "HierarchicalPathFinderOverlayInfo" or "CombatDebugOverlayInfo" or
            "WarheadDebugOverlayInfo" or "TerrainGeometryOverlayInfo" or "WithColoredOverlayInfo" or
            "CellTriggerOverlayInfo" or "CustomTerrainDebugOverlayInfo" or "RenderDebugStateInfo" or "PlayerRadarTerrainInfo" or
            "ProductionIconOverlayManagerInfo"));
}

[OptionalMixin("OpenRA.Mods.Common", "OpenRA.Mods.Common.Traits.Render.RenderSprites", Id = "lab.sprites")]
public static class NoSprites
{
    [Inject("Tick", At.Head, Cancellable = true)]
    public static void SkipAnimation(CallbackInfo callback) => callback.Cancel();
}
