// Copyright (c) 2025-2026 Dominic DiCostanzo. Licensed under AGPL-3.0.
using Hl7.Fhir.Model;
using System;
using System.Threading.Tasks;

namespace AriaAPI.Core
{
    /// <summary>
    /// Turns a create call's raw result into the created resource, recovering from a body-less
    /// (<c>Prefer: return=minimal</c>) response via the <c>Location</c> header.
    /// </summary>
    internal static class CreateResultRecovery
    {
        /// <summary>
        /// Returns <paramref name="created"/> when the server sent it back; otherwise reads the
        /// resource at the captured <c>Location</c>. Never returns <see langword="null"/>.
        /// </summary>
        /// <exception cref="FhirCreateOutcomeUnknownException">
        /// No body and no usable Location, or the follow-up read failed / found nothing.
        /// </exception>
        public static async Task<TResource> RecoverAsync<TResource>(
            TResource? created,
            CreateResponseInfo info,
            string resourceType,
            Func<string, Task<TResource?>> readById)
            where TResource : Resource
        {
            if (created is not null)
                return created;

            var id = TryParseId(info.Location, resourceType);
            if (id is null)
                throw new FhirCreateOutcomeUnknownException(resourceType, info.StatusCode);

            TResource? fetched;
            try
            {
                fetched = await readById(id).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                throw new FhirCreateOutcomeUnknownException(resourceType, info.StatusCode, id, ex);
            }

            return fetched ?? throw new FhirCreateOutcomeUnknownException(resourceType, info.StatusCode, id);
        }

        /// <summary>
        /// Extracts the logical id from a create <c>Location</c>, e.g.
        /// <c>https://host/fhir/r4/DocumentReference/abc/_history/1</c> or <c>DocumentReference/abc</c>.
        /// Returns <see langword="null"/> if the location doesn't name a <paramref name="resourceType"/>.
        /// </summary>
        public static string? TryParseId(string? location, string resourceType)
        {
            if (string.IsNullOrWhiteSpace(location))
                return null;

            var path = Uri.TryCreate(location, UriKind.Absolute, out var absolute)
                ? absolute.AbsolutePath
                : location.Split('?', '#')[0];

            var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
            var typeIndex = Array.FindLastIndex(segments, s => string.Equals(s, resourceType, StringComparison.Ordinal));
            if (typeIndex < 0 || typeIndex + 1 >= segments.Length)
                return null;

            var id = Uri.UnescapeDataString(segments[typeIndex + 1]);
            return string.IsNullOrWhiteSpace(id) || id == "_history" ? null : id;
        }
    }
}
