namespace Siraj.Core.Quran;

public static class AutoScrollPace
{
    public static readonly int[] Steps = [20, 30, 40, 50, 60, 75, 90, 105, 120, 150, 180, 240, 300];
    public const int DefaultSeconds = 90;

    public static int Clamp(int seconds)
    {
        int best = Steps[0];
        int bestDiff = Math.Abs(seconds - best);
        for (int i = 1; i < Steps.Length; i++)
        {
            int diff = Math.Abs(seconds - Steps[i]);
            if (diff < bestDiff)
            {
                best = Steps[i];
                bestDiff = diff;
            }
        }
        return best;
    }

    public static int Faster(int seconds)
    {
        int index = Array.IndexOf(Steps, Clamp(seconds));
        return Steps[Math.Max(0, index - 1)];
    }

    public static int Slower(int seconds)
    {
        int index = Array.IndexOf(Steps, Clamp(seconds));
        return Steps[Math.Min(Steps.Length - 1, index + 1)];
    }

    public static int EffectiveSeconds(int seconds, bool twoPageSpread)
    {
        int clamped = Clamp(seconds);
        return twoPageSpread ? clamped * 2 : clamped;
    }

    public static string FormatPace(int seconds)
    {
        int s = Math.Max(0, seconds);
        return $"{s / 60}:{s % 60:00}";
    }
}
