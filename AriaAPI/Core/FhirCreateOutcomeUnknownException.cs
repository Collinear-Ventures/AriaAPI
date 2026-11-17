// Copyright (c) 2025-2026 Dominic DiCostanzo. Licensed under AGPL-3.0.
using System;
using System.Net;

namespace AriaAPI.Core
{
    /// <summary>
    /// Thrown when the server accepted a create but the created resource could not be obtained:
    /// the response had no body (e.g. the server honored <c>Prefer: return=minimal</c>) and either
    /// carried no usable <c>Location</c> header or the follow-up read of that location failed.
    /// <para>
    /// <b>The resource may well exist on the server.</b> Callers must not treat this as an ordinary
    /// failure and blindly retry the create, or they will produce duplicates. When
    /// <see cref="CreatedId"/> is set the resource is known to exist under that id.
    /// </para>
    /// </summary>
    public sealed class FhirCreateOutcomeUnknownException : Exception
    {
        /// <summary>The FHIR resource type that was being created (e.g. <c>DocumentReference</c>).</summary>
        public string ResourceType { get; }

        /// <summary>HTTP status of the create response, if one was observed.</summary>
        public HttpStatusCode? StatusCode { get; }

        /// <summary>
        /// The server-assigned id parsed from the <c>Location</c> header, when one was present.
        /// Non-null means the resource was created and only the follow-up read failed.
        /// </summary>
        public string? CreatedId { get; }

        /// <summary>Initializes a new instance of the <see cref="FhirCreateOutcomeUnknownException"/> class.</summary>
        public FhirCreateOutcomeUnknownException(
            string resourceType,
            HttpStatusCode? statusCode,
            string? createdId = null,
            Exception? innerException = null)
            : base(BuildMessage(resourceType, statusCode, createdId), innerException)
        {
            ResourceType = resourceType;
            StatusCode = statusCode;
            CreatedId = createdId;
        }

        private static string BuildMessage(string resourceType, HttpStatusCode? statusCode, string? createdId)
        {
            var status = statusCode.HasValue ? $"HTTP {(int)statusCode.Value}" : "no status observed";
            return createdId is null
                ? $"The server accepted the {resourceType} create ({status}) but returned neither the created resource nor a usable Location header. The resource may exist; do not retry the create without checking first."
                : $"The server created {resourceType}/{createdId} ({status}) but returned no body, and reading it back failed.";
        }
    }
}
