namespace Atlas.Core.Runtime;

/// <summary>
/// Bounded A* over a walkability grid (cells indexed [x, y], 4-neighborhood).
/// Pure and allocation-light enough for per-tick replanning on a local window:
/// callers should pass a cropped window around the player/target, not a whole map.
/// Unknown/blocked cells are simply false in the walkable grid passed in.
/// Returns the cell path excluding the start cell, or null when unreachable
/// or the node budget is exhausted (never a partial guess).
/// </summary>
public static class GridPathfinder
{
    public static List<(int X, int Y)>? FindPath(bool[,] walkable, (int X, int Y) start, (int X, int Y) goal, int maxNodes = 20000)
    {
        ArgumentNullException.ThrowIfNull(walkable);
        int w = walkable.GetLength(0), h = walkable.GetLength(1);
        if (!Inside(start, w, h) || !Inside(goal, w, h) || !walkable[start.X, start.Y] || !walkable[goal.X, goal.Y])
            return null;
        if (start == goal)
            return new List<(int X, int Y)>();

        var cameFrom = new Dictionary<(int X, int Y), (int X, int Y)>();
        var gScore = new Dictionary<(int X, int Y), int> { [start] = 0 };
        var open = new PriorityQueue<(int X, int Y), int>();
        open.Enqueue(start, Heuristic(start, goal));
        int visited = 0;

        while (open.Count > 0)
        {
            var current = open.Dequeue();
            if (current == goal)
                return Reconstruct(cameFrom, start, goal);
            if (++visited > maxNodes)
                return null;

            foreach (var next in Neighbors(current, walkable, w, h))
            {
                int tentative = gScore[current] + 1;
                if (tentative < gScore.GetValueOrDefault(next, int.MaxValue))
                {
                    gScore[next] = tentative;
                    cameFrom[next] = current;
                    open.Enqueue(next, tentative + Heuristic(next, goal));
                }
            }
        }
        return null;
    }

    private static List<(int X, int Y)> Reconstruct(Dictionary<(int X, int Y), (int X, int Y)> cameFrom,
        (int X, int Y) start, (int X, int Y) goal)
    {
        var path = new List<(int X, int Y)>();
        var node = goal;
        while (node != start)
        {
            path.Add(node);
            node = cameFrom[node];
        }
        path.Reverse();
        return path;
    }

    private static IEnumerable<(int X, int Y)> Neighbors((int X, int Y) cell, bool[,] walkable, int w, int h)
    {
        if (cell.X > 0 && walkable[cell.X - 1, cell.Y]) yield return (cell.X - 1, cell.Y);
        if (cell.X + 1 < w && walkable[cell.X + 1, cell.Y]) yield return (cell.X + 1, cell.Y);
        if (cell.Y > 0 && walkable[cell.X, cell.Y - 1]) yield return (cell.X, cell.Y - 1);
        if (cell.Y + 1 < h && walkable[cell.X, cell.Y + 1]) yield return (cell.X, cell.Y + 1);
    }

    private static bool Inside((int X, int Y) cell, int w, int h) =>
        cell.X >= 0 && cell.Y >= 0 && cell.X < w && cell.Y < h;

    private static int Heuristic((int X, int Y) a, (int X, int Y) b) =>
        Math.Abs(a.X - b.X) + Math.Abs(a.Y - b.Y);
}
