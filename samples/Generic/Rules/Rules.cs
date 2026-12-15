using Astra.Mixin;
using Inventory;

namespace InventoryRules;

[Mixin(typeof(Box<int>), Id = "inventory.count")]
public class Count
{
#pragma warning disable CS0649
    [Shadow] private readonly int value; // Bound to the host field at weave time.
#pragma warning restore CS0649
    [Shadow] private int Copy(int item) => throw new NotSupportedException();

    [ModifyReturnValue(nameof(Box<int>.Read))]
    private int Double(int result) => result + Copy(value);
}

[Mixin(typeof(Box<int>), Id = "inventory.tags")]
public static class Tags
{
    [ModifyReturnValue(nameof(Box<int>.Tag), GenericArguments = new[] { typeof(string) })]
    public static string Label(string text) => text + "!";
}

[Mixin(typeof(Packing), Id = "inventory.packing")]
public static class Charges
{
    [ModifyReturnValue(nameof(Packing.Cost), GenericArguments = new[] { typeof(string) })]
    public static int Discount(int cost) => cost - 2;

    [ModifyArg(nameof(Packing.Units), typeof(Packing), "Keep", 0, CallGenericArguments = new[] { typeof(int) })]
    public static int Extra(int units) => units + 1;
}
