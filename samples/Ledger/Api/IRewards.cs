namespace Ledger.Api;

// Shared by the two mods. The host does not reference this assembly.
public interface IRewards
{
    int Visits { get; }
    int Claim();
}
