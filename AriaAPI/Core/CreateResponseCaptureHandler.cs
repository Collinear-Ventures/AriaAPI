// Copyright (c) 2025-2026 Dominic DiCostanzo. Licensed under AGPL-3.0.
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace AriaAPI.Core
{
    /// <summary>
    /// Status code and <c>Location</c> header of the most recent POST observed by
    /// <see cref="CreateResponseCaptureHandler"/> within one create call.
    /// </summary>
    internal sealed class CreateResponseInfo
    {
        /// <summary>HTTP status of the create response, or <see langword="null"/> if none was observed.</summary>
        public HttpStatusCode? StatusCode { get; set; }

        /// <summary>The response's <c>Location</c> (or <c>Content-Location</c>) header, if any.</summary>
        public string? Location { get; set; }
    }

    /// <summary>
    /// Records the status code and <c>Location</c> header of create (POST) responses so a create
    /// that comes back without a body (e.g. the server honoring <c>Prefer: return=minimal</c>) can
    /// still be resolved to the server-assigned id.
    /// <para>
    /// Firely's <c>FhirClient.LastResult</c> can't be used for this: the <see cref="ClientConfigurator"/>
    /// shares one client across concurrent requests, so "last" belongs to whichever request finished
    /// most recently. Instead the caller opts in with <see cref="BeginCapture"/>, which places a
    /// mutable holder in an <see cref="AsyncLocal{T}"/>; the holder object flows <i>down</i> into this
    /// handler and the handler writes into it, so the caller sees the values without relying on
    /// AsyncLocal changes flowing back up (they don't).
    /// </para>
    /// </summary>
    internal sealed class CreateResponseCaptureHandler : DelegatingHandler
    {
        private static readonly AsyncLocal<CreateResponseInfo?> _current = new();

        public CreateResponseCaptureHandler()
        {
        }

        public CreateResponseCaptureHandler(HttpMessageHandler inner) : base(inner)
        {
        }

        /// <summary>
        /// Starts capturing for the current async flow and returns the holder the handler fills in.
        /// Call from inside an <c>async</c> method: the runtime restores the previous AsyncLocal value
        /// when that method returns, so the capture is scoped to it without explicit cleanup.
        /// </summary>
        internal static CreateResponseInfo BeginCapture()
        {
            var info = new CreateResponseInfo();
            _current.Value = info;
            return info;
        }

        /// <inheritdoc />
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);

            if (_current.Value is { } info && request.Method == HttpMethod.Post)
            {
                // Last attempt wins if a transient-fault retry re-sent the POST.
                info.StatusCode = response.StatusCode;
                info.Location = response.Headers.Location?.ToString()
                    ?? response.Content?.Headers.ContentLocation?.ToString();
            }

            return response;
        }
    }
}
