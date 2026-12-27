namespace T6.Game;

// Bot_UpdateSteeringInput / Bot_ApplyTurnRates, unchanged client 0081ea30 / 0081e730.
// Each expression retains the original SSE spill or x87 double evaluation boundary.
internal static class T6BotSteering
{
    internal static float WrappedDelta(float desired, float current)
    {
        float turns = (desired - current) * BitConverter.Int32BitsToSingle(0x3b360b61);
        return (float)(((double)turns - MathF.Floor(turns + 0.5f)) * 360.0);
    }
    internal static float Rate(float hip, float adsRate, float ads) =>
        (float)((double)hip + ((double)adsRate - hip) * ads);
    internal static void Update(float averagePitch, float averageYaw, float ads,
        float pitchRate, float yawRate, float sensitivity, bool scaleAxes, bool accelerate,
        float acceleration, ref float pitchVelocity, ref float yawVelocity, ref float pitch, ref float yaw)
    {
        float hipScale = (1f - ads) * 0.25f;
        float yawDelta = WrappedDelta(averageYaw, yaw);
        float yawAxis = Math.Clamp(yawDelta / (yawRate * (ads * 0.1f + hipScale)), -1f, 1f);
        if (ads >= BitConverter.Int32BitsToSingle(0x3f733333) && MathF.Abs(yawDelta) > 1f)
        {
            float scaled = yawDelta * 0.05f, sign = scaled < 0f ? -1f : 1f;
            float magnitude = sign * scaled;
            yawAxis = Math.Clamp((magnitude * -1.4f / (1f - (magnitude + 1.4f))) * sign, -1f, 1f);
        }
        double quotient = WrappedDelta(averagePitch, pitch) /
            ((double)pitchRate * ((double)ads * (double)0.2f + hipScale));
        float pitchAxis = quotient >= 1.0 ? 1f : (float)quotient;
        if (pitchAxis <= -1f) pitchAxis = -1f;
        if (scaleAxes)
        {
            float ap = MathF.Abs(pitchAxis), ay = MathF.Abs(yawAxis);
            if (ay < ap) yawAxis *= 1f - (ap - ay);
            else pitchAxis *= 1f - (ay - ap);
        }
        float targetPitch = MathF.Abs(pitchAxis) * (pitchRate * sensitivity);
        float targetYaw = MathF.Abs(yawAxis) * (yawRate * sensitivity);
        if (accelerate)
        {
            float amount = (acceleration * sensitivity) * 0.05f;
            pitchVelocity = targetPitch > pitchVelocity ? Math.Min(targetPitch, pitchVelocity + amount) : targetPitch;
            yawVelocity = targetYaw > yawVelocity ? Math.Min(targetYaw, yawVelocity + amount) : targetYaw;
        }
        else { pitchVelocity = targetPitch; yawVelocity = targetYaw; }
        pitch += (pitchVelocity * 0.05f) * (pitchAxis < 0f ? -1f : 1f);
        yaw += (yawVelocity * 0.05f) * (yawAxis < 0f ? -1f : 1f);
    }
    internal static void WrapAverage(float desiredPitch, float desiredYaw, ref float averagePitch, ref float averageYaw)
    {
        float dp = WrappedDelta(desiredPitch, 0), dy = WrappedDelta(desiredYaw, 0);
        float ap = WrappedDelta(averagePitch, 0), ay = WrappedDelta(averageYaw, 0);
        if ((dy < 0 && ay > 0) || (dy > 0 && ay < 0))
        {
            float turns = ay * BitConverter.Int32BitsToSingle(unchecked((int)0xbb360b61));
            float wrapped = (float)(((double)turns - MathF.Floor(turns)) * 360.0);
            float negative = wrapped - 360f;
            averageYaw = negative >= 0f ? negative : wrapped;
        }
        if ((dp <= 0 && ap > 0) || (dp >= 0 && ap < 0)) averagePitch = desiredPitch;
    }
}
