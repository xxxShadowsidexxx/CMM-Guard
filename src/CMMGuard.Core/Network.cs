namespace CMMGuard.Core;

public sealed record Adapter(Guid Id, uint Index, string Name, bool Enabled);
public sealed record Route(uint Index, string Destination);
public sealed record NetworkSnapshot(IReadOnlyList<Adapter> Adapters, IReadOnlyList<Route> Routes)
{
    // Include both halves of a split default, as commonly installed by VPNs.
    public IReadOnlyList<Adapter> Candidates()
    {
        var candidates = new List<Adapter>();
        foreach (var route in Routes)
        {
            if (route.Destination is not ("0.0.0.0/0" or "::/0" or "0.0.0.0/1" or "128.0.0.0/1"
                or "::/1" or "8000::/1"))
                continue;

            var adapter = Adapters.SingleOrDefault(a => a.Index == route.Index)
                ?? throw new InvalidOperationException($"Route {route.Destination} references unknown interface {route.Index}.");
            if (adapter.Enabled && (adapter.Id == Guid.Empty || Adapters.Count(a => a.Id == adapter.Id) != 1))
                throw new InvalidOperationException($"Interface {adapter.Index} has no unique stable identifier.");
            if (adapter.Enabled && candidates.All(a => a.Id != adapter.Id))
                candidates.Add(adapter);
        }

        return candidates.OrderBy(a => a.Index).ToArray();
    }
}

public interface INetwork
{
    NetworkSnapshot Snapshot();
    Adapter Read(Guid id);
    void SetEnabled(Guid id, bool enabled);
}

public enum GameState { Running, Exited }

public interface IGameTarget : IDisposable
{
    GameState Observe();
    void Terminate();
}

public interface IGame
{
    // Null means Windows confirmed no matching process. Ambiguity or access failure must throw.
    IGameTarget? Find(string imagePath);
}
