using System;
using System.Collections.Generic;

namespace FavoriteMusicPlayer.Tests
{
    internal static class Program
    {
        private static int total;
        private static int failed;

        private static int Main()
        {
            AllFailedRetryTrackerTests.RunAll();
            StreamInfoCacheFileTests.RunAll();
            UiSoundRoutingTests.RunAll();

            Console.WriteLine();
            Console.WriteLine("Total: " + total + ", Passed: " + (total - failed) + ", Failed: " + failed);
            return failed == 0 ? 0 : 1;
        }

        internal static void Run(string name, Action test)
        {
            total++;
            try
            {
                test();
                Console.WriteLine("PASS " + name);
            }
            catch (Exception ex)
            {
                failed++;
                Console.WriteLine("FAIL " + name + ": " + ex.Message);
            }
        }
    }

    internal static class Assert
    {
        public static void True(bool condition, string message)
        {
            if (!condition)
            {
                throw new Exception(message);
            }
        }

        public static void False(bool condition, string message)
        {
            if (condition)
            {
                throw new Exception(message);
            }
        }

        public static void Equal<T>(T expected, T actual, string message)
        {
            if (!EqualityComparer<T>.Default.Equals(expected, actual))
            {
                throw new Exception(message + " (expected: " + Format(expected) + ", actual: " + Format(actual) + ")");
            }
        }

        public static void NotNull(object value, string message)
        {
            if (value == null)
            {
                throw new Exception(message);
            }
        }

        public static void Null(object value, string message)
        {
            if (value != null)
            {
                throw new Exception(message);
            }
        }

        private static string Format(object value)
        {
            return value == null ? "<null>" : value.ToString();
        }
    }
}
