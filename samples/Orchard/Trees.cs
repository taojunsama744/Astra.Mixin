namespace Orchard;

public sealed class AppleTree
{
    private int _ripe = 3;

    public int Harvest()
    {
        int picked = _ripe;
        _ripe = 0;
        return picked;
    }
}

public sealed class PearTree
{
    private int _ripe = 2;

    public int Harvest()
    {
        int picked = _ripe;
        _ripe = 0;
        return picked;
    }
}
