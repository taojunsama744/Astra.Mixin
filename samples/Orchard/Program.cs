using Orchard;

if (args is [] or ["rewards"] or ["round"])
{
    var rewards = new Rewards();
    rewards.OpenCrate();
    Console.WriteLine($"果园礼箱    {rewards}");
    if (args is ["rewards"]) return;
}

if (args is ["round"])
{
    foreach (int limit in new[] { 2, 6 })
    {
        var basket = new Basket();
        int picked = basket.Collect(limit);
        Console.WriteLine($"容量 {limit}    收获 {picked}    采摘顺序 {basket.Visited}    标记 {basket.Marked}    已关门 {basket.Closed}");
    }
    Console.WriteLine($"节庆奖励 +{Festival.Reward()}");
    return;
}

var apple = new AppleTree();
var pear = new PearTree();
int first = apple.Harvest();
int second = apple.Harvest();
int other = pear.Harvest();
Console.WriteLine($"苹果 +{first}    再摘同一棵树 +{second}    梨 +{other}");
