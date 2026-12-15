namespace Delivery;

public static class Rates
{
    public static int Calls { get; private set; }

    public static int Estimate(int boxes)
    {
        Calls++;
        return checked(boxes * 6);
    }
}
