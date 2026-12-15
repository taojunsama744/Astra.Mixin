namespace Market;

public static class Pricing
{
    public static int Subtotal(int units) => checked(units * Catalog.UnitPrice);
}
