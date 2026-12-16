namespace FarmStand.Contracts;

// This is the only type shared by the two mods. 两个模组只依赖这份共同契约。
public interface IQuoteHistory
{
    int Units { get; }
    int Highest { get; }
    event Action<string, int> Quoted;
}
