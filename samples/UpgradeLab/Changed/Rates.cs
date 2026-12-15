namespace Delivery;

public static class Rates
{
    public static int Calls { get; private set; }

    public static int Quote(int boxes)
    {
        Calls++;
        return checked(boxes * 6);
    }
}
