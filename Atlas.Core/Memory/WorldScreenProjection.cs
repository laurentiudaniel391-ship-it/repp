namespace Atlas.Core.Memory;

/// <summary>Fail-closed projection. Selecting a mode is an explicit assertion that its
/// calibration has been validated for the configured viewport and game build.</summary>
public static class WorldScreenProjection
{
    public static (int X, int Y) Project(OffsetsFile offsets, float x, float z,
        (float X, float Z)? player, float[]? matrix) =>
        Project(offsets, x, z, player, matrix, worldZ: offsets.DefaultWorldZ, tanHalfFovY: 0);

    public static (int X, int Y) Project(OffsetsFile offsets, float x, float z,
        (float X, float Z)? player, float[]? matrix, double worldZ, double tanHalfFovY)
    {
        if (!float.IsFinite(x) || !float.IsFinite(z) || offsets.ScreenWidth <= 1 || offsets.ScreenHeight <= 1)
            return (-1, -1);

        double sx, sy;
        switch (offsets.ScreenProjectionMode)
        {
            case "affine":
                if (player is not { } p || !float.IsFinite(p.X) || !float.IsFinite(p.Z) ||
                    !double.IsFinite(offsets.AffineA) || !double.IsFinite(offsets.AffineB) ||
                    !double.IsFinite(offsets.AffineC) || !double.IsFinite(offsets.AffineD))
                    return (-1, -1);
                double determinant = offsets.AffineA * offsets.AffineD - offsets.AffineB * offsets.AffineC;
                if (!double.IsFinite(determinant) || Math.Abs(determinant) < 1e-9)
                    return (-1, -1);
                double dx = (double)x - p.X, dz = (double)z - p.Z;
                sx = offsets.ScreenAnchorX + offsets.AffineA * dx + offsets.AffineB * dz;
                sy = offsets.ScreenAnchorY + offsets.AffineC * dx + offsets.AffineD * dz;
                break;
            case "gridlinear":
                if (player is not { } gp || !float.IsFinite(gp.X) || !float.IsFinite(gp.Z) ||
                    !double.IsFinite(offsets.GridScreenM00) || !double.IsFinite(offsets.GridScreenM01) ||
                    !double.IsFinite(offsets.GridScreenM10) || !double.IsFinite(offsets.GridScreenM11))
                    return (-1, -1);
                double gdet = offsets.GridScreenM00 * offsets.GridScreenM11 -
                              offsets.GridScreenM01 * offsets.GridScreenM10;
                if (!double.IsFinite(gdet) || Math.Abs(gdet) < 1e-9)
                    return (-1, -1);
                double relX = (double)x - gp.X, relY = (double)z - gp.Z;
                sx = offsets.ScreenAnchorX + offsets.GridScreenM00 * relX + offsets.GridScreenM01 * relY;
                sy = offsets.ScreenAnchorY + offsets.GridScreenM10 * relX + offsets.GridScreenM11 * relY;
                break;
            case "camera":
                if (matrix is not { Length: 16 } || matrix.Any(v => !float.IsFinite(v)))
                    return (-1, -1);
                double cx = (double)matrix[0] * x + (double)matrix[2] * z + matrix[3];
                double cy = (double)matrix[4] * x + (double)matrix[6] * z + matrix[7];
                double cw = (double)matrix[12] * x + (double)matrix[14] * z + matrix[15];
                if (cw <= 1e-6)
                    return (-1, -1);
                sx = (cx / cw + 1d) / 2d * offsets.ScreenWidth;
                sy = (1d - cy / cw) / 2d * offsets.ScreenHeight;
                break;
            case "viewfov":
                if (!double.IsFinite(offsets.WorldToGridRatio) || offsets.WorldToGridRatio <= 1e-6)
                    return (-1, -1);
                return ProjectWorld(offsets, x * offsets.WorldToGridRatio, z * offsets.WorldToGridRatio,
                    worldZ, matrix, tanHalfFovY);
            default:
                // Includes missing, disabled, and unknown modes. No automatic fallback.
                return (-1, -1);
        }
        return ToViewportPixel(offsets, sx, sy);
    }

    /// <summary>Projects 3D world coordinates (e.g. Render.WorldPosition) using the view matrix and tan(fovY/2).</summary>
    public static (int X, int Y) ProjectWorld(OffsetsFile offsets, double wx, double wy, double wz,
        float[]? matrix, double tanHalfFovY)
    {
        if (offsets.ScreenProjectionMode != "viewfov" ||
            offsets.ScreenWidth <= 1 || offsets.ScreenHeight <= 1 ||
            !double.IsFinite(wx) || !double.IsFinite(wy) || !double.IsFinite(wz) ||
            matrix is not { Length: 16 } || matrix.Any(v => !float.IsFinite(v)) ||
            !double.IsFinite(tanHalfFovY) || tanHalfFovY <= 1e-6)
            return (-1, -1);

        if (!TryProjectWorldRaw(offsets.ScreenProjectionMode, wx, wy, wz, matrix, tanHalfFovY,
                offsets.ScreenWidth, offsets.ScreenHeight, out double sx, out double sy))
            return (-1, -1);
        return ToViewportPixel(offsets, sx, sy);
    }

    /// <summary>Projects 3D world coordinates to unclamped screen coordinates for ray/stride steering.</summary>
    public static bool TryProjectWorldUnclamped(double wx, double wy, double wz,
        float[]? matrix, double tanHalfFovY, int screenWidth, int screenHeight, out double sx, out double sy) =>
        TryProjectWorldRaw("viewfov", wx, wy, wz, matrix, tanHalfFovY, screenWidth, screenHeight, out sx, out sy);

    private static bool TryProjectWorldRaw(string mode, double wx, double wy, double wz,
        float[]? matrix, double tanHalfFovY, int screenWidth, int screenHeight, out double sx, out double sy)
    {
        sx = -1;
        sy = -1;
        if (mode != "viewfov" ||
            screenWidth <= 1 || screenHeight <= 1 ||
            !double.IsFinite(wx) || !double.IsFinite(wy) || !double.IsFinite(wz) ||
            matrix is not { Length: 16 } || matrix.Any(v => !float.IsFinite(v)) ||
            !double.IsFinite(tanHalfFovY) || tanHalfFovY <= 1e-6)
            return false;

        double vx = wx * matrix[0] + wy * matrix[4] + wz * matrix[8] + matrix[12];
        double vy = wx * matrix[1] + wy * matrix[5] + wz * matrix[9] + matrix[13];
        double vz = wx * matrix[2] + wy * matrix[6] + wz * matrix[10] + matrix[14];
        if (vz <= 1e-3)
            return false;

        double aspect = (double)screenWidth / screenHeight;
        double ndcX = vx / (vz * tanHalfFovY * aspect);
        double ndcY = vy / (vz * tanHalfFovY);
        sx = (ndcX + 1d) / 2d * screenWidth;
        sy = (1d - ndcY) / 2d * screenHeight;
        return double.IsFinite(sx) && double.IsFinite(sy);
    }

    private static (int X, int Y) ToViewportPixel(OffsetsFile offsets, double sx, double sy)
    {
        if (!double.IsFinite(sx) || !double.IsFinite(sy) ||
            sx < 0 || sy < 0 || sx >= offsets.ScreenWidth || sy >= offsets.ScreenHeight)
            return (-1, -1);
        int px = (int)Math.Round(sx), py = (int)Math.Round(sy);
        return px < offsets.ScreenWidth && py < offsets.ScreenHeight ? (px, py) : (-1, -1);
    }
}
