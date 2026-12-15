namespace Orchard;

// The two editions keep the same API. Only the order of their rewards changes.
public sealed class Rewards
{
    private readonly Dictionary<string, int> _items = new();

    public void Give(string itemId, int count) => _items[itemId] = count;

    public void OpenCrate()
    {
#if REORDERED
        Give("pear", 2);
        Give("honey", 1);
        Give("apple", 3);
#else
        Give("apple", 3);
        Give("pear", 2);
        Give("honey", 1);
#endif
    }

    public override string ToString() => $"苹果 +{_items["apple"]}    梨 +{_items["pear"]}    蜂蜜 +{_items["honey"]}";
}
