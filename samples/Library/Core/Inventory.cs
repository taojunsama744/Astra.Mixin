namespace Library;

public class Inventory
{
    protected int Copies = 3;

    protected bool TryTake()
    {
        if (Copies == 0) return false;
        Copies--;
        return true;
    }

    protected int Charge(int days) => 2 * days;

    public int Remaining => Copies;
}
