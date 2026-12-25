using Api.Data.Entities;

namespace Api.Engine;

/// <summary>Which units of a building's grid feed a unit. One rule, so the tick and the status shown to the player agree.</summary>
public static class UnitLinks
{
    /// <summary>The neighbours whose link points at <paramref name="unit"/>.</summary>
    public static List<BuildingUnit> Incoming(BuildingUnit unit, IReadOnlyDictionary<(int, int), BuildingUnit> unitsByPosition)
    {
        var incoming = new List<BuildingUnit>();
        void Add(int dx, int dy, Func<BuildingUnit, bool> pointsHere)
        {
            if (unitsByPosition.TryGetValue((unit.GridX + dx, unit.GridY + dy), out var neighbour) && pointsHere(neighbour))
            {
                incoming.Add(neighbour);
            }
        }

        Add(-1, 0, neighbour => neighbour.LinkRight);
        Add(1, 0, neighbour => neighbour.LinkLeft);
        Add(0, -1, neighbour => neighbour.LinkDown);
        Add(0, 1, neighbour => neighbour.LinkUp);
        Add(-1, -1, neighbour => neighbour.LinkDownRight);
        Add(1, -1, neighbour => neighbour.LinkDownLeft);
        Add(-1, 1, neighbour => neighbour.LinkUpRight);
        Add(1, 1, neighbour => neighbour.LinkUpLeft);
        return incoming;
    }
}
