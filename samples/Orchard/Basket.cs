namespace Orchard;

// The same method visits two kinds of tree, in a fixed physical call order.
public sealed class Basket
{
    public int Picked { get; private set; }
    public string Visited { get; private set; } = "";
    public string Marked { get; private set; } = "";
    public bool Closed { get; private set; }

    public void PickApple(int tree) => Pick(tree);
    public void PickPear(int tree) => Pick(tree);
    public void MarkLast() => Marked += Visited[^1];

    private void Pick(int tree)
    {
        Visited += tree;
        Picked++;
    }

    public int Collect(int capacity)
    {
        try
        {
            PickApple(1);
            PickPear(2);
            PickApple(3);
            PickPear(4);
            PickApple(5);
            return Picked;
        }
        finally
        {
            Closed = true;
        }
    }
}

public static class Festival
{
    public static int Reward() => 1;
}
