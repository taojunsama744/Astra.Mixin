using Astra.Mixin;
using OpenRA.Mods.Common.Traits;

// An alternative to Storage. Enable one capacity rule at a time.
// 这是 Storage 的另一种写法。选用其中一种，避免重复扩容。
[Mixin(typeof(PlayerResources), Id = "lab.capacity")]
public static class Capacity
{
    [ModifyExpressionValue(nameof(PlayerResources.AddStorageCapacity))]
    [Expression("this.ResourceCapacity + capacity")]
    public static int Add(int current, int capacity) => checked(current + capacity / 2);

    [ModifyExpressionValue(nameof(PlayerResources.RemoveStorageCapacity))]
    [Expression("this.ResourceCapacity - capacity")]
    public static int Remove(int current, int capacity) => checked(current - capacity / 2);
}
