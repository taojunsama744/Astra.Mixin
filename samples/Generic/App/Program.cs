using Inventory;

var numbers = new Box<int>(4);
var labels = new Box<string>("red");
#if BROKEN
int cost = Packing.Cost<int>();
#else
int cost = Packing.Cost<string>();
#endif
Console.WriteLine($"boxes={numbers.Read()},{labels.Read()} " +
    $"tags={numbers.Tag("A")},{numbers.Tag(7)},{labels.Tag("A")} " +
    $"cost={cost},{Packing.Cost<int>()} units={Packing.Units()}");

namespace Inventory
{
    public sealed class Box<T>(T initial)
    {
        private readonly T value = initial;
        private T Copy(T item) => item;
        public T Read() => value;
        public U Tag<U>(U tag) => tag;
    }

    public static class Packing
    {
#if BROKEN
        public static int Cost<T>() where T : struct => 10;
#else
        public static int Cost<T>() => 10;
#endif
        private static T Keep<T>(T value) => value;
        public static int Units() => Keep(3) + Keep("ab").Length;
    }
}
