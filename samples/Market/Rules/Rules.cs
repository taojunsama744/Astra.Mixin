namespace Market.Promotions;

public static class Rules
{
    public static int Discount(int subtotal) => checked(subtotal * 4) / 5;
}
