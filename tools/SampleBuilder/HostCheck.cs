using System;

namespace SampleBuilder
{
    internal static class HostCheck
    {
        public static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}
