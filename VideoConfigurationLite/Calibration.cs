namespace VideoConfigurationLite;

// Both searches assume the measured value never decreases as the control value increases.
internal static class CalibrationSearch
{
    // Highest control value whose measurement is at or below target; null if even the lowest exceeds it.
    public static async Task<int?> FindHighestAtOrBelow(int low, int high, int target, Func<int, Task<int>> measure)
    {
        if (await measure(low) > target) return null;
        int lo = low, hi = high;
        while (lo < hi)
        {
            int mid = lo + (hi - lo + 1) / 2;
            if (await measure(mid) <= target) lo = mid; else hi = mid - 1;
        }
        return lo;
    }

    // Lowest control value whose measurement is at or above target; null if even the highest falls short.
    public static async Task<int?> FindLowestAtOrAbove(int low, int high, int target, Func<int, Task<int>> measure)
    {
        if (await measure(high) < target) return null;
        int lo = low, hi = high;
        while (lo < hi)
        {
            int mid = lo + (hi - lo) / 2;
            if (await measure(mid) >= target) hi = mid; else lo = mid + 1;
        }
        return hi;
    }
}
