using Astra.Mixin;
using Oligopoly;

[Mixin(typeof(Company), Id = "market.sale")]
public static class Sale
{
    // Discount the getter so purchases, sales and portfolio valuations use the same price.  价格读取统一打折，因此买入、卖出和估值使用同一价格。
    [Inject("get_SharePrice", At.Return, CaptureInstance = true)]
    public static void HalfPrice(Company company, CallbackRef<decimal> result)
    {
        if (company.Name == "Bingoo") result.ReturnValue /= 2;
    }
}
