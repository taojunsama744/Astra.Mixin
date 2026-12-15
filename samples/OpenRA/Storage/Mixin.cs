using Astra.Mixin;
using OpenRA.Mods.Common.Traits;

[Mixin(typeof(PlayerResources), Id = "lab.storage")]
public static class Storage
{
    // Apply the same rule on construction and removal so selling a silo releases all its capacity.  同一个处理器对称地处理新增和拆除，防止拆掉仓库后留下额外容量。
    [Inject(nameof(PlayerResources.AddStorageCapacity), At.Head)]
    [AlsoTarget(nameof(PlayerResources.RemoveStorageCapacity))]
    public static void Expand(ref int capacity, CallbackRef callback)
        => capacity = checked(capacity + capacity / 2);
}
