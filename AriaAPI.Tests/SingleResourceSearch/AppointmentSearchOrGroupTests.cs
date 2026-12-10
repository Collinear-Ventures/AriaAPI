// Copyright (c) 2025-2026 Dominic DiCostanzo. Licensed under AGPL-3.0.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using AriaAPI.API.SingleResourceSearch;
using AriaAPI.API.SearchHelpers;
using AriaAPI.Core;
using AriaAPI.Resources.Includes;
using Hl7.Fhir.Model;
using Xunit;
using Params = AriaAPI.API.SingleResourceSearch.AppointmentSearch.AppointmentSearchParams;

namespace AriaAPI.Tests.SingleResourceSearch
{
    /// <summary>
    /// Tests for the opt-in comma-OR <c>service-type</c> mode
    /// (<see cref="Params.ServiceTypesAsOrGroup"/>) and the shared <c>CloneForSlice</c> helper.
    /// </summary>
    public sealed class AppointmentSearchOrGroupTests
    {
        private static readonly DateTimeOffset BaseStart = new(2026, 12, 23, 0, 0, 0, TimeSpan.Zero);
        private static readonly DateTimeOffset BaseEnd = BaseStart.AddDays(1);

        private static IReadOnlyList<FanOutSearchHelper.FanOutParam> ServiceTypeParams(Params p) =>
            AppointmentSearch.BuildAppointmentFanOutParams(p)
                .Where(f => f.Key == "service-type")
                .ToList();

        [Fact]
        public void ServiceTypesAsOrGroup_DefaultsToFalse()
        {
            Assert.False(new Params().ServiceTypesAsOrGroup);
        }

        [Fact]
        public void FlagOn_TrimsDropsBlanksAndDedupesCaseInsensitively_AsOneCommaValue()
        {
            var p = new Params
            {
                ServiceTypes = new List<string> { "A", " B", "", "a", "C" },
                ServiceTypesAsOrGroup = true
            };

            var st = Assert.Single(ServiceTypeParams(p));

            Assert.True(st.PreserveCommas);
            var value = Assert.Single(st.Values);
            Assert.Equal("A,B,C", value);
        }

        [Fact]
        public void FlagOn_KeepsFirstOccurrenceCasing()
        {
            var p = new Params
            {
                ServiceTypes = new List<string> { "b", "A", "B", "a" },
                ServiceTypesAsOrGroup = true
            };

            var st = Assert.Single(ServiceTypeParams(p));

            Assert.Equal("b,A", Assert.Single(st.Values));
        }

        [Fact]
        public void FlagOn_OnlyBlankTypes_OmitsServiceTypeParam()
        {
            var p = new Params
            {
                ServiceTypes = new List<string> { "", "   ", "\t" },
                ServiceTypesAsOrGroup = true
            };

            Assert.Empty(ServiceTypeParams(p));
        }

        [Fact]
        public void FlagOn_SingleType_ProducesSingleValueWithPreserveCommas()
        {
            var p = new Params
            {
                ServiceTypes = new List<string> { "ONLY" },
                ServiceTypesAsOrGroup = true
            };

            var st = Assert.Single(ServiceTypeParams(p));

            Assert.True(st.PreserveCommas);
            Assert.Equal("ONLY", Assert.Single(st.Values));
        }

        [Fact]
        public void FlagOff_CarriesIndividualTypes_WithoutPreserveCommas()
        {
            var p = new Params
            {
                ServiceTypes = new List<string> { "A", "B", "C" }
            };

            var st = Assert.Single(ServiceTypeParams(p));

            Assert.False(st.PreserveCommas);
            Assert.Equal(new[] { "A", "B", "C" }, st.Values);
        }

        [Fact]
        public void FlagOn_NoServiceTypes_OmitsServiceTypeParam()
        {
            Assert.Empty(ServiceTypeParams(new Params { ServiceTypesAsOrGroup = true }));
            Assert.Empty(ServiceTypeParams(new Params
            {
                ServiceTypes = new List<string>(),
                ServiceTypesAsOrGroup = true
            }));
        }

        [Fact]
        public void FlagOn_TypeContainingComma_ThrowsArgumentException()
        {
            var p = new Params
            {
                ServiceTypes = new List<string> { "A", "B,C" },
                ServiceTypesAsOrGroup = true
            };

            var ex = Assert.Throws<ArgumentException>(() => AppointmentSearch.BuildAppointmentFanOutParams(p));
            Assert.Contains("B,C", ex.Message);
        }

        [Fact]
        public void FlagOff_TypeContainingComma_DoesNotThrow()
        {
            var p = new Params { ServiceTypes = new List<string> { "A,B" } };

            var st = Assert.Single(ServiceTypeParams(p));

            Assert.False(st.PreserveCommas);
        }

        [Fact]
        public void OtherFanOutParams_AreUnaffectedByFlag()
        {
            var p = new Params
            {
                Actors = new List<string> { "Practitioner/FAKE_1" },
                Patients = new List<string> { "Patient/FAKE_2", "Patient/FAKE_3" },
                ServiceTypes = new List<string> { "A", "B" },
                ServiceTypesAsOrGroup = true
            };

            var fanOuts = AppointmentSearch.BuildAppointmentFanOutParams(p);

            Assert.Equal(new[] { "actor", "patient", "service-type" }, fanOuts.Select(f => f.Key));
            Assert.False(fanOuts.Single(f => f.Key == "patient").PreserveCommas);
            Assert.Equal(2, fanOuts.Single(f => f.Key == "patient").Values.Count);
        }

        // ---- CloneForSlice ----

        [Fact]
        public void CloneForSlice_TakesSliceBounds_AndCopiesFlag()
        {
            var p = new Params
            {
                Start = BaseStart,
                End = BaseEnd,
                ServiceTypes = new List<string> { "A", "B" },
                ServiceTypesAsOrGroup = true
            };
            var sliceStart = BaseStart.AddHours(2);
            var sliceEnd = BaseStart.AddHours(9);

            var clone = AppointmentSearch.CloneForSlice(p, sliceStart, sliceEnd);

            Assert.Equal(sliceStart, clone.Start);
            Assert.Equal(sliceEnd, clone.End);
            Assert.True(clone.ServiceTypesAsOrGroup);
            Assert.NotSame(p, clone);
        }

        [Fact]
        public void CloneForSlice_CopiesEverySettablePropertyExceptStartAndEnd()
        {
            var settable = typeof(Params)
                .GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(pi => pi.SetMethod is not null && pi.SetMethod.IsPublic)
                .ToList();

            // Sanity: reflection sees the properties we expect (guards against an empty/vacuous test).
            Assert.Contains(settable, pi => pi.Name == nameof(Params.ServiceTypesAsOrGroup));
            Assert.Contains(settable, pi => pi.Name == nameof(Params.Start));

            var source = new Params();
            var distinct = new Dictionary<string, object?>();
            foreach (var pi in settable.Where(pi => pi.Name is not (nameof(Params.Start) or nameof(Params.End))))
            {
                var value = NonDefaultValueFor(pi);
                pi.SetValue(source, value);
                distinct[pi.Name] = value;
            }
            var withBounds = CopyWithBounds(source, BaseStart, BaseEnd);

            var sliceStart = BaseStart.AddHours(1);
            var sliceEnd = BaseStart.AddHours(5);
            var clone = AppointmentSearch.CloneForSlice(withBounds, sliceStart, sliceEnd);

            Assert.Equal(sliceStart, clone.Start);
            Assert.Equal(sliceEnd, clone.End);

            foreach (var pi in settable.Where(pi => pi.Name is not (nameof(Params.Start) or nameof(Params.End))))
            {
                var expected = distinct[pi.Name];
                var actual = pi.GetValue(clone);
                Assert.True(
                    Equals(expected, actual),
                    $"CloneForSlice did not copy property '{pi.Name}'. Add it to CloneForSlice.");
            }
        }

        private static Params CopyWithBounds(Params source, DateTimeOffset start, DateTimeOffset end)
        {
            var copy = new Params();
            foreach (var pi in typeof(Params).GetProperties(BindingFlags.Public | BindingFlags.Instance)
                         .Where(pi => pi.SetMethod is not null && pi.SetMethod.IsPublic))
            {
                if (pi.Name == nameof(Params.Start)) pi.SetValue(copy, start);
                else if (pi.Name == nameof(Params.End)) pi.SetValue(copy, end);
                else pi.SetValue(copy, pi.GetValue(source));
            }
            return copy;
        }

        /// <summary>
        /// Builds a value that differs from the property's default so a missed copy is detected.
        /// Reference values are returned as singletons so equality is by reference where needed.
        /// Fails loudly for property types this test does not know how to populate.
        /// </summary>
        private static object? NonDefaultValueFor(PropertyInfo pi)
        {
            var t = pi.PropertyType;
            var underlying = Nullable.GetUnderlyingType(t) ?? t;

            if (underlying == typeof(bool))
            {
                var current = (bool?)pi.GetValue(new Params()) ?? false;
                return !current;
            }
            if (underlying == typeof(int)) return 12345;
            if (underlying == typeof(string)) return "FAKE_" + pi.Name;
            if (underlying == typeof(DateTimeOffset)) return BaseStart.AddDays(3);
            if (underlying == typeof(Appointment.AppointmentStatus)) return Appointment.AppointmentStatus.Cancelled;
            if (t == typeof(List<string>)) return new List<string> { "FAKE_" + pi.Name };
            if (t == typeof(List<SearchTypes.AppointmentCategory>))
                return new List<SearchTypes.AppointmentCategory> { default };
            if (t == typeof(IEnumerable<string>)) return new List<string> { "FAKE_" + pi.Name };
            if (t == typeof(IEnumerable<AppointmentInclude>))
                return new List<AppointmentInclude> { default };

            throw new InvalidOperationException(
                $"Add a non-default test value for property '{pi.Name}' of type {t} in {nameof(NonDefaultValueFor)}.");
        }
    }
}
