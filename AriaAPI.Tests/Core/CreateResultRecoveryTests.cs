// Copyright (c) 2025-2026 Dominic DiCostanzo. Licensed under AGPL-3.0.
using AriaAPI.Core;
using Hl7.Fhir.Model;
using Hl7.Fhir.Rest;
using RichardSzalay.MockHttp;
using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using Xunit;
using Task = System.Threading.Tasks.Task;

namespace AriaAPI.Tests.Core
{
    /// <summary>
    /// Tests for <see cref="CreateResultRecovery"/> and <see cref="CreateResponseCaptureHandler"/>:
    /// a create answered with an empty 201 (server honoring <c>Prefer: return=minimal</c>) must
    /// resolve to the created resource via Location, or fail loudly — never return null.
    /// </summary>
    public sealed class CreateResultRecoveryTests
    {
        private const string BaseUrl = "https://aria.test/fhir/r4";
        private const string DocJson =
            "{\"resourceType\":\"DocumentReference\",\"id\":\"Doc-1\",\"status\":\"current\",\"subject\":{\"reference\":\"Patient/P-1\"}}";

        [Theory]
        [InlineData("https://aria.test/fhir/r4/DocumentReference/Doc-1/_history/1", "Doc-1")]
        [InlineData("https://aria.test/fhir/r4/DocumentReference/Doc-1", "Doc-1")]
        [InlineData("DocumentReference/Doc-1/_history/2", "Doc-1")]
        [InlineData("DocumentReference/DocumentReference-1606-5-6", "DocumentReference-1606-5-6")]
        public void TryParseId_ExtractsLogicalId(string location, string expected)
        {
            Assert.Equal(expected, CreateResultRecovery.TryParseId(location, "DocumentReference"));
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("https://aria.test/fhir/r4/Task/T-1")]
        [InlineData("https://aria.test/fhir/r4/DocumentReference")]
        [InlineData("https://aria.test/fhir/r4/DocumentReference/_history")]
        public void TryParseId_ReturnsNull_WhenLocationDoesNotNameResource(string? location)
        {
            Assert.Null(CreateResultRecovery.TryParseId(location, "DocumentReference"));
        }

        [Fact]
        public async Task RecoverAsync_ReturnsCreated_WithoutReading_WhenBodyPresent()
        {
            var created = new DocumentReference { Id = "Doc-1" };
            var reads = 0;

            var result = await CreateResultRecovery.RecoverAsync(
                created, new CreateResponseInfo(), "DocumentReference",
                _ => { reads++; return Task.FromResult<DocumentReference?>(null); });

            Assert.Same(created, result);
            Assert.Equal(0, reads);
        }

        [Fact]
        public async Task RecoverAsync_Throws_WithNoCreatedId_WhenNoBodyAndNoLocation()
        {
            var info = new CreateResponseInfo { StatusCode = HttpStatusCode.Created };

            var ex = await Assert.ThrowsAsync<FhirCreateOutcomeUnknownException>(() =>
                CreateResultRecovery.RecoverAsync<DocumentReference>(
                    null, info, "DocumentReference", _ => Task.FromResult<DocumentReference?>(null)));

            Assert.Null(ex.CreatedId);
            Assert.Equal(HttpStatusCode.Created, ex.StatusCode);
            Assert.Equal("DocumentReference", ex.ResourceType);
        }

        [Fact]
        public async Task RecoverAsync_Throws_WithCreatedId_WhenReadBackFails()
        {
            var info = new CreateResponseInfo
            {
                StatusCode = HttpStatusCode.Created,
                Location = BaseUrl + "/DocumentReference/Doc-1/_history/1",
            };

            var ex = await Assert.ThrowsAsync<FhirCreateOutcomeUnknownException>(() =>
                CreateResultRecovery.RecoverAsync<DocumentReference>(
                    null, info, "DocumentReference", _ => throw new HttpRequestException("boom")));

            Assert.Equal("Doc-1", ex.CreatedId);
            Assert.IsType<HttpRequestException>(ex.InnerException);
        }

        [Fact]
        public async Task RecoverAsync_DoesNotWrapCancellation()
        {
            var info = new CreateResponseInfo { Location = "DocumentReference/Doc-1" };

            await Assert.ThrowsAsync<OperationCanceledException>(() =>
                CreateResultRecovery.RecoverAsync<DocumentReference>(
                    null, info, "DocumentReference", _ => throw new OperationCanceledException()));
        }

        /// <summary>
        /// End to end through Firely's real FhirClient: an empty 201 + Location yields the resource
        /// read back from that Location, not null.
        /// </summary>
        [Fact]
        public async Task EmptyCreated_WithLocation_IsRecoveredViaReadBack()
        {
            var mock = new MockHttpMessageHandler();
            mock.When(HttpMethod.Post, BaseUrl + "/DocumentReference")
                .Respond(_ =>
                {
                    var r = new HttpResponseMessage(HttpStatusCode.Created) { Content = new ByteArrayContent([]) };
                    r.Headers.Location = new Uri(BaseUrl + "/DocumentReference/Doc-1/_history/1");
                    return r;
                });
            // Firely itself follows Location (versioned) when Representation was requested; our
            // fallback reads the unversioned id when it doesn't. Serve both.
            mock.When(HttpMethod.Get, BaseUrl + "/DocumentReference/Doc-1/_history/1")
                .Respond("application/fhir+json", DocJson);
            mock.When(HttpMethod.Get, BaseUrl + "/DocumentReference/Doc-1")
                .Respond("application/fhir+json", DocJson);

            var result = await CreateViaPipelineAsync(mock);

            Assert.Equal("Doc-1", result.Id);
            Assert.Equal("Patient/P-1", result.Subject?.Reference);
        }

        /// <summary>
        /// A consumer that builds its own settings and still sends return=minimal: Firely hands back
        /// null, and the Location fallback is what recovers the resource.
        /// </summary>
        [Fact]
        public async Task EmptyCreated_WithLocation_UnderMinimalPreference_IsRecoveredByFallback()
        {
            var mock = new MockHttpMessageHandler();
            mock.When(HttpMethod.Post, BaseUrl + "/DocumentReference")
                .Respond(_ =>
                {
                    var r = new HttpResponseMessage(HttpStatusCode.Created) { Content = new ByteArrayContent([]) };
                    r.Headers.Location = new Uri(BaseUrl + "/DocumentReference/Doc-1/_history/1");
                    return r;
                });
            var unversionedReads = 0;
            mock.When(HttpMethod.Get, BaseUrl + "/DocumentReference/Doc-1")
                .Respond(_ =>
                {
                    unversionedReads++;
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(DocJson, System.Text.Encoding.UTF8, "application/fhir+json"),
                    };
                });

            var result = await CreateViaPipelineAsync(mock, ReturnPreference.Minimal);

            Assert.Equal("Doc-1", result.Id);
            Assert.Equal(1, unversionedReads);
        }

        /// <summary>The exact ARIA failure: empty 201, no Location — must throw, not return null.</summary>
        [Fact]
        public async Task EmptyCreated_WithoutLocation_Throws()
        {
            var mock = new MockHttpMessageHandler();
            mock.When(HttpMethod.Post, BaseUrl + "/DocumentReference")
                .Respond(_ => new HttpResponseMessage(HttpStatusCode.Created) { Content = new ByteArrayContent([]) });

            var ex = await Assert.ThrowsAsync<FhirCreateOutcomeUnknownException>(() => CreateViaPipelineAsync(mock));

            Assert.Equal(HttpStatusCode.Created, ex.StatusCode);
            Assert.Null(ex.CreatedId);
        }

        [Fact]
        public async Task RepresentationPreference_SendsReturnRepresentation()
        {
            string? prefer = null;
            var mock = new MockHttpMessageHandler();
            mock.When(HttpMethod.Post, BaseUrl + "/DocumentReference")
                .Respond(req =>
                {
                    prefer = string.Join(",", req.Headers.GetValues("Prefer"));
                    return new HttpResponseMessage(HttpStatusCode.Created)
                    {
                        Content = new StringContent(DocJson, System.Text.Encoding.UTF8, "application/fhir+json"),
                    };
                });

            var result = await CreateViaPipelineAsync(mock);

            Assert.Equal("Doc-1", result.Id);
            Assert.Contains("return=representation", prefer);
            Assert.DoesNotContain("return=minimal", prefer);
        }

        /// <summary>
        /// Mirrors AriaFhirClient.CreateAsync (capture → Firely create → recover) with the same
        /// client settings the DI registration uses, minus auth.
        /// </summary>
        private static async Task<DocumentReference> CreateViaPipelineAsync(
            MockHttpMessageHandler mock, ReturnPreference preference = ReturnPreference.Representation)
        {
            var settings = new FhirClientSettings
            {
                PreferredFormat = ResourceFormat.Json,
                UseFhirVersionInAcceptHeader = true,
                UseAsync = true,
                ReturnPreference = preference,
                VerifyFhirVersion = false,
            };
            using var client = new FhirClient(BaseUrl, settings, new CreateResponseCaptureHandler(mock));

            var capture = CreateResponseCaptureHandler.BeginCapture();
            var created = await client.CreateAsync(new DocumentReference { Status = DocumentReferenceStatus.Current });

            return await CreateResultRecovery.RecoverAsync(
                created, capture, "DocumentReference",
                id => client.ReadAsync<DocumentReference>($"DocumentReference/{id}"));
        }
    }
}
