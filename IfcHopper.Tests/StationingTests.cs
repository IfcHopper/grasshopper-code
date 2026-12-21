using System;
using System.Linq;
using IfcHopper.Core.Model;
using Xunit;

namespace IfcHopper.Tests
{
    public class StationingTests
    {
        [Fact]
        public void WithoutReferents_TheStationIsTheDistance()
        {
            var stationing = new Stationing(Array.Empty<(double, double)>());
            Assert.Equal(123.4, stationing.StationAt(123.4), 12);
            Assert.Equal(new[] { 0.0, 50, 100 }, stationing.Multiples(50, 0, 120).Select(m => m.Distance));
            Assert.Empty(stationing.Jumps());
        }

        [Fact]
        public void StationsCountOnFromTheStartStation_AndBackBeforeIt()
        {
            var stationing = new Stationing(new[] { (10.0, 1000.0) });
            Assert.Equal(1000, stationing.StationAt(10), 12);
            Assert.Equal(1090, stationing.StationAt(100), 12);
            Assert.Equal(990, stationing.StationAt(0), 12);

            // 1000 is at distance 10, 1100 at 110; nothing below 990 is in range.
            var multiples = stationing.Multiples(100, 0, 150);
            Assert.Equal(new[] { (10.0, 1000.0), (110.0, 1100.0) }, multiples.Select(m => (Math.Round(m.Distance, 9), m.Station)));
        }

        [Fact]
        public void AJump_RestartsTheMultiplesAtItsNewValue()
        {
            // 0 at the start; at distance 250 the station jumps back from 250 to 230.
            var stationing = new Stationing(new[] { (0.0, 0.0), (250.0, 230.0) });
            Assert.Equal(249, stationing.StationAt(249), 12);
            Assert.Equal(230, stationing.StationAt(250), 12);
            Assert.Equal(280, stationing.StationAt(300), 12);
            Assert.Equal(new[] { (250.0, 250.0, 230.0) }, stationing.Jumps());

            var multiples = stationing.Multiples(100, 0, 400).Select(m => (Math.Round(m.Distance, 9), m.Station)).ToArray();
            Assert.Equal(new[] { (0.0, 0.0), (100.0, 100.0), (200.0, 200.0), (320.0, 300.0) }, multiples);
        }

        [Fact]
        public void DistancesOf_InvertsStationAt_BeforeBetweenAndAfterReferents()
        {
            var stationing = new Stationing(new[] { (10.0, 1000.0), (200.0, 1300.0) });
            Assert.Equal(new[] { 5.0 }, stationing.DistancesOf(995));
            Assert.Equal(new[] { 100.0 }, stationing.DistancesOf(1090));
            Assert.Equal(new[] { 250.0 }, stationing.DistancesOf(1350));
            Assert.Equal(new[] { 42.5 }, new Stationing(Array.Empty<(double, double)>()).DistancesOf(42.5));
        }

        [Fact]
        public void DistancesOf_IsEmptyInTheGapOfAForwardJump()
        {
            // At 200 the station jumps from 1190 to 1300: 1250 does not exist, 1300 is at the jump.
            var stationing = new Stationing(new[] { (10.0, 1000.0), (200.0, 1300.0) });
            Assert.Empty(stationing.DistancesOf(1250));
            Assert.Equal(new[] { 200.0 }, stationing.DistancesOf(1300));
        }

        [Fact]
        public void DistancesOf_ListsEveryDistance_WhereABackwardJumpRepeatsStations()
        {
            // At 250 the station jumps back from 250 to 230: 240 is at 240 and again at 260.
            var stationing = new Stationing(new[] { (0.0, 0.0), (250.0, 230.0) });
            Assert.Equal(new[] { 240.0, 260.0 }, stationing.DistancesOf(240).Select(d => Math.Round(d, 9)));
            // 250 is reached only after the jump: the value before it does not count, as in StationAt.
            Assert.Equal(new[] { 270.0 }, stationing.DistancesOf(250).Select(d => Math.Round(d, 9)));
        }

        [Fact]
        public void DistancesOf_RejectsNonFiniteStations() => Assert.Throws<ArgumentException>(() => new Stationing(Array.Empty<(double, double)>()).DistancesOf(double.NaN));

        [Fact]
        public void AMultipleReachedAtAJump_CountsOnlyAfterIt()
        {
            // Station 200 is reached at distance 200, where the station jumps to 300: only the value after the jump is listed.
            var stationing = new Stationing(new[] { (0.0, 0.0), (200.0, 300.0) });
            var stations = stationing.Multiples(100, 0, 300).Select(m => m.Station).ToArray();
            Assert.Equal(new[] { 0.0, 100, 300, 400 }, stations);
        }

        [Fact]
        public void BothEndsOfTheRangeAreIncluded()
        {
            var stationing = new Stationing(new[] { (0.0, 20.0) });
            Assert.Equal(new[] { 0.0, 80 }, stationing.Multiples(20, 0, 80).Select(m => Math.Round(m.Distance, 9)).Where(d => d == 0 || d == 80));
            Assert.Equal(5, stationing.Multiples(20, 0, 80).Count);
        }

        [Fact]
        public void RoundingDoesNotDropMultiples()
        {
            // 0.1 is not exact in binary; the multiple at 0.3 must still be found.
            var stationing = new Stationing(Array.Empty<(double, double)>());
            Assert.Equal(4, stationing.Multiples(0.1, 0, 0.3).Count);
        }

        [Fact]
        public void AtTheSameDistance_TheLastReferentGiven_Applies()
        {
            var stationing = new Stationing(new[] { (5.0, 100.0), (5.0, 200.0) });
            Assert.Single(stationing.Breakpoints);
            Assert.Equal(200, stationing.StationAt(5), 12);
        }

        [Theory]
        [InlineData(0)]
        [InlineData(-5)]
        [InlineData(double.NaN)]
        [InlineData(double.PositiveInfinity)]
        public void InvalidIntervalsAreRejected(double interval)
        {
            var stationing = new Stationing(Array.Empty<(double, double)>());
            Assert.Throws<ArgumentException>(() => stationing.Multiples(interval, 0, 10));
        }

        [Fact]
        public void TooManyMultiplesAreRejected()
        {
            var stationing = new Stationing(Array.Empty<(double, double)>());
            Assert.Throws<ArgumentException>(() => stationing.Multiples(1e-6, 0, 10000));
        }

        [Fact]
        public void NonFiniteBreakpointsAreRejected() =>
            Assert.Throws<ArgumentException>(() => new Stationing(new[] { (double.NaN, 0.0) }));

        [Fact]
        public void TheStationingOfAnAlignmentComesFromItsReferents()
        {
            var alignment = new Alignment("Track", AlignmentEditTests.OtherCurves());
            var jump = new Referent("Jump", 300);
            jump.SetStation(1250);
            alignment.AddReferents(new[] { jump, new Referent("No station", 100) });
            alignment.AddStartStation(1000);

            var stationing = Stationing.Of(alignment);
            Assert.Equal(new[] { (0.0, 1000.0), (300.0, 1250.0) }, stationing.Breakpoints);
            Assert.Equal(1100, stationing.StationAt(100), 9);
            Assert.Equal(1260, stationing.StationAt(310), 9);
        }

        [Theory]
        [InlineData(1234.0, 10, 100.0)]
        [InlineData(1.0, 10, 0.1)]
        [InlineData(30.0, 10, 2.0)]
        [InlineData(7000.0, 10, 500.0)]
        [InlineData(0.004, 4, 0.001)]
        public void RoundStepsAre125TimesAPowerOfTen(double span, int count, double expected) =>
            Assert.Equal(expected, Stationing.RoundStep(span, count), 12);

        [Fact]
        public void SampleDistances_KeepChordsWithinTheTolerance()
        {
            var alignment = new Alignment("Track", AlignmentEditTests.OtherCurves(), AlignmentEditTests.OtherProfile());
            var path = alignment.Path;
            const double tolerance = 0.001;
            var distances = path.SampleDistances(tolerance);

            Assert.Equal(0, distances[0]);
            Assert.Equal(path.Length, distances[distances.Count - 1], 9);
            Assert.True(distances.Zip(distances.Skip(1), (a, b) => b > a).All(increasing => increasing));
            // Segment ends: 40 and 90 in plan, 60 and 150 in height.
            foreach (var end in new[] { 40.0, 90, 60, 150 }) Assert.Contains(distances, d => Math.Abs(d - end) < 1e-6);

            // The middle of each chord is near the line, in plan and in height.
            for (int i = 0; i + 1 < distances.Count; i++)
            {
                var a = path.PlacementAt(distances[i]).Origin;
                var b = path.PlacementAt(distances[i + 1]).Origin;
                var middle = path.PlacementAt((distances[i] + distances[i + 1]) / 2).Origin;
                var deviation = Math.Sqrt(Enumerable.Range(0, 3).Sum(k => Math.Pow((a[k] + b[k]) / 2 - middle[k], 2)));
                Assert.True(deviation < tolerance * 1.01, $"Chord {i} deviates {deviation} m.");
            }
        }

        [Fact]
        public void SampleDistances_RejectsInvalidTolerances()
        {
            var path = new Alignment("Track", AlignmentEditTests.OtherCurves()).Path;
            Assert.Throws<ArgumentOutOfRangeException>(() => path.SampleDistances(0));
        }
    }
}
