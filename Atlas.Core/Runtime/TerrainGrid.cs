namespace Atlas.Core.Runtime;

/// <summary>
/// Nibble-packed walkability grid from AreaInstance.Terrain (two cells per byte,
/// even X in low nibble, odd X in high nibble; 0 = blocked, 1..5 = walkable clearance).
/// </summary>
public sealed class TerrainGrid
{
    public TerrainGrid(int bytesPerRow, int height, byte[] data)
    {
        if (bytesPerRow <= 0) throw new ArgumentOutOfRangeException(nameof(bytesPerRow));
        if (height <= 0) throw new ArgumentOutOfRangeException(nameof(height));
        ArgumentNullException.ThrowIfNull(data);
        if (data.Length < bytesPerRow * height)
            throw new ArgumentException("Terrain buffer smaller than bytesPerRow * height.", nameof(data));

        BytesPerRow = bytesPerRow;
        Width = bytesPerRow * 2;
        Height = height;
        Data = data;
    }

    public int BytesPerRow { get; }
    public int Width { get; }
    public int Height { get; }
    public byte[] Data { get; }

    public int GetCellValue(int x, int y)
    {
        if (x < 0 || y < 0 || x >= Width || y >= Height)
            return 0;
        byte b = Data[y * BytesPerRow + (x >> 1)];
        return (x & 1) == 0 ? (b & 0x0F) : ((b >> 4) & 0x0F);
    }

    public bool IsWalkable(int x, int y, int minClearance = 1) =>
        GetCellValue(x, y) >= minClearance;

    /// <summary>Extracts a local cropped walkability window [0..width-1, 0..height-1]
    /// anchored at (originX, originY) for bounded A* in <see cref="GridPathfinder"/>.</summary>
    public bool[,] ExtractWindow(int originX, int originY, int width, int height, int minClearance = 1)
    {
        var window = new bool[width, height];
        for (int lx = 0; lx < width; lx++)
        {
            int wx = originX + lx;
            if (wx < 0 || wx >= Width) continue;
            int byteCol = wx >> 1;
            bool lowNibble = (wx & 1) == 0;
            for (int ly = 0; ly < height; ly++)
            {
                int wy = originY + ly;
                if (wy < 0 || wy >= Height) continue;
                byte b = Data[wy * BytesPerRow + byteCol];
                int val = lowNibble ? (b & 0x0F) : ((b >> 4) & 0x0F);
                window[lx, ly] = val >= minClearance;
            }
        }
        return window;
    }

    /// <summary>Finds a bounded A* grid path from start to goal (or nearest walkable cell around goal
    /// within snapRadius), returning grid coordinates excluding start, or null if unreachable.</summary>
    public List<(int X, int Y)>? FindPath((int X, int Y) start, (int X, int Y) goal,
        int padding = 64, int maxNodes = 20000, int minClearance = 1, int goalSnapRadius = 3)
    {
        if (!IsWalkable(start.X, start.Y, minClearance))
            return null;

        var resolvedGoal = ResolveWalkableGoal(goal, minClearance, goalSnapRadius);
        if (resolvedGoal is not { } g)
            return null;
        if (start == g)
            return new List<(int X, int Y)>();

        int minX = Math.Max(0, Math.Min(start.X, g.X) - padding);
        int minY = Math.Max(0, Math.Min(start.Y, g.Y) - padding);
        int maxX = Math.Min(Width - 1, Math.Max(start.X, g.X) + padding);
        int maxY = Math.Min(Height - 1, Math.Max(start.Y, g.Y) + padding);
        int w = maxX - minX + 1;
        int h = maxY - minY + 1;
        if (w <= 0 || h <= 0)
            return null;

        bool[,] window = ExtractWindow(minX, minY, w, h, minClearance);
        var localPath = GridPathfinder.FindPath(
            window,
            (start.X - minX, start.Y - minY),
            (g.X - minX, g.Y - minY),
            maxNodes);
        if (localPath is null)
            return null;

        var result = new List<(int X, int Y)>(localPath.Count);
        foreach (var p in localPath)
            result.Add((p.X + minX, p.Y + minY));
        return result;
    }

    /// <summary>Picks a lookahead waypoint along a grid path that preserves clear line-of-sight
    /// up to maxLookaheadCells ahead, avoiding micro-step clicking.</summary>
    public (int X, int Y) SelectLookaheadWaypoint((int X, int Y) start, IReadOnlyList<(int X, int Y)> path,
        int maxLookaheadCells = 48, int minClearance = 1)
    {
        if (path.Count == 0)
            return start;
        int limit = Math.Min(path.Count - 1, maxLookaheadCells);
        (int X, int Y) best = path[0];
        for (int i = 1; i <= limit; i++)
        {
            var candidate = path[i];
            if (HasClearLine(start, candidate, minClearance))
                best = candidate;
            else
                break;
        }
        return best;
    }

    /// <summary>Bresenham grid line-of-sight check over walkable cells.</summary>
    public bool HasClearLine((int X, int Y) a, (int X, int Y) b, int minClearance = 1)
    {
        int x0 = a.X, y0 = a.Y, x1 = b.X, y1 = b.Y;
        int dx = Math.Abs(x1 - x0), sx = x0 < x1 ? 1 : -1;
        int dy = -Math.Abs(y1 - y0), sy = y0 < y1 ? 1 : -1;
        int err = dx + dy;
        while (true)
        {
            if (!IsWalkable(x0, y0, minClearance))
                return false;
            if (x0 == x1 && y0 == y1)
                return true;
            int e2 = 2 * err;
            if (e2 >= dy) { err += dy; x0 += sx; }
            if (e2 <= dx) { err += dx; y0 += sy; }
        }
    }

    public (int X, int Y)? FindNearestWalkable((int X, int Y) cell, int minClearance = 1, int maxRadius = 3) =>
        ResolveWalkableGoal(cell, minClearance, maxRadius);

    private (int X, int Y)? ResolveWalkableGoal((int X, int Y) goal, int minClearance, int maxRadius)
    {
        if (IsWalkable(goal.X, goal.Y, minClearance))
            return goal;
        for (int r = 1; r <= maxRadius; r++)
        {
            (int X, int Y)? best = null;
            int bestDistSq = int.MaxValue;
            for (int dx = -r; dx <= r; dx++)
            {
                for (int dy = -r; dy <= r; dy++)
                {
                    if (Math.Abs(dx) != r && Math.Abs(dy) != r) continue;
                    int nx = goal.X + dx, ny = goal.Y + dy;
                    if (!IsWalkable(nx, ny, minClearance)) continue;
                    int d2 = dx * dx + dy * dy;
                    if (d2 < bestDistSq)
                    {
                        bestDistSq = d2;
                        best = (nx, ny);
                    }
                }
            }
            if (best is not null)
                return best;
        }
        return null;
    }
}
