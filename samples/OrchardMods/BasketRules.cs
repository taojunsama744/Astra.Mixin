using Astra.Mixin;
using Orchard;

// Patch only Basket.Collect so both tree types keep their original harvest rules.  改动只发生在游戏的 Basket.Collect 里，两棵树自己的采摘规则保持不变。
[Mixin(typeof(Basket), Id = "farm.route")]
public static class BasketRules
{
    // Check capacity before each pick. Try capacity + 1 for an extra slot.  每次摘果前都检查容量。想试试扩容，把 capacity 改成 capacity + 1。
    [Inject(nameof(Basket.Collect), At.Invoke, Owner = typeof(Basket), Member = nameof(Basket.PickApple),
        Shift = Shift.Before, Cancellable = true, CaptureInstance = true, Require = 5)]
    [AlsoAt(At.Invoke, Owner = typeof(Basket), Member = nameof(Basket.PickPear))]
    public static void CheckSpace(Basket self, int capacity, CallbackInfo<int> callback)
    {
        if (self.Picked >= capacity)
            callback.CancelWith(self.Picked);
    }

    // The first pear and third apple are the second and fifth stops on this route.  第一次摘梨、第三次摘苹果，分别是路线的第 2、5 棵树。
    [Inject(nameof(Basket.Collect), At.Invoke, Owner = typeof(Basket), Member = nameof(Basket.PickPear),
        AtOrdinal = 0, Shift = Shift.After, CaptureInstance = true, Require = 2)]
    [AlsoAt(At.Invoke, Owner = typeof(Basket), Member = nameof(Basket.PickApple), AtOrdinal = 2)]
    public static void Mark(Basket self) => self.MarkLast();
}
