using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Options;
using Promethix.CloudflareTunnelOperator.Hosting.Admission;
using Promethix.CloudflareTunnelOperator.Routing.Application;
using Promethix.CloudflareTunnelOperator.Routing.Integrations.Cloudflare;
using Promethix.CloudflareTunnelOperator.Routing.Integrations.Kubernetes;

namespace Promethix.CloudflareTunnelOperator.Routing.Tests;

public sealed class TunnelPublicHostnameAdmissionServiceTests
{
    [Fact]
    public async Task ValidateAsyncShouldAllowDeleteOperations()
    {
        var service = CreateService();
        var review = new AdmissionReview
        {
            Request = new AdmissionRequest
            {
                Uid = "123",
                Operation = "DELETE",
            },
        };

        var response = await service.ValidateAsync(review, CancellationToken.None);

        _ = response.Response.Should().NotBeNull();
        _ = response.Response.Allowed.Should().BeTrue();
    }

    [Fact]
    public async Task ValidateAsyncShouldAllowDeletingManagedResourceUpdates()
    {
        var service = CreateService();
        var resource = CreateResource("public", "public-tunnel", "rate-limit-test.example.com");
        resource.Metadata.DeletionTimestamp = DateTime.UtcNow;
        resource.Spec.Target = new TunnelTargetSpec
        {
            Mode = "ingress",
            Ingress = new TunnelIngressTargetSpec
            {
                ClassName = "traefik-cloudflare-tunnel",
            },
        };

        var response = await service.ValidateAsync(CreateReview("UPDATE", resource), CancellationToken.None);

        _ = response.Response.Should().NotBeNull();
        _ = response.Response.Allowed.Should().BeTrue();
    }

    [Fact]
    public async Task ValidateAsyncShouldAllowUnmanagedResources()
    {
        var service = CreateService();
        var resource = CreateResource("other", "other-tunnel", "whoami.example.com");
        var review = CreateReview("CREATE", resource);

        var response = await service.ValidateAsync(review, CancellationToken.None);

        _ = response.Response.Should().NotBeNull();
        _ = response.Response.Allowed.Should().BeTrue();
    }

    [Fact]
    public async Task ValidateAsyncShouldRejectInvalidManagedResources()
    {
        var service = CreateService();
        var resource = CreateResource("public", "public-tunnel", "whoami.example.com");
        resource.Spec.Target = new TunnelTargetSpec
        {
            Mode = "ingress",
            Ingress = new TunnelIngressTargetSpec
            {
                ClassName = "wrong-ingress",
            },
        };

        var review = CreateReview("CREATE", resource);

        var response = await service.ValidateAsync(review, CancellationToken.None);

        _ = response.Response.Should().NotBeNull();
        _ = response.Response.Allowed.Should().BeFalse();
        _ = response.Response.Status!.Message.Should().Contain("does not match managed ingress class");
    }

    [Fact]
    public async Task ValidateAsyncShouldAllowIngressServiceMatchingConfiguredTargetWhenOverrideDisabled()
    {
        var service = CreateService();
        var resource = CreateResource("public", "public-tunnel", "whoami.example.com");
        resource.Spec.Target = new TunnelTargetSpec
        {
            Mode = "ingress",
            Ingress = new TunnelIngressTargetSpec
            {
                ClassName = "traefik-cloudflare-tunnel",
                Service = new TunnelIngressServiceTargetSpec
                {
                    Name = "traefik-cloudflare-tunnel",
                    Namespace = "edge-system",
                    Port = 443,
                    Scheme = "https",
                },
            },
        };

        var response = await service.ValidateAsync(CreateReview("CREATE", resource), CancellationToken.None);

        _ = response.Response.Should().NotBeNull();
        _ = response.Response.Allowed.Should().BeTrue();
    }

    [Fact]
    public async Task ValidateAsyncShouldRejectIngressServiceOverrideWhenItTargetsDifferentService()
    {
        var service = CreateService();
        var resource = CreateResource("public", "public-tunnel", "whoami.example.com");
        resource.Spec.Target = new TunnelTargetSpec
        {
            Mode = "ingress",
            Ingress = new TunnelIngressTargetSpec
            {
                ClassName = "traefik-cloudflare-tunnel",
                Service = new TunnelIngressServiceTargetSpec
                {
                    Name = "other-ingress",
                    Namespace = "edge-system",
                    Port = 443,
                    Scheme = "https",
                },
            },
        };

        var response = await service.ValidateAsync(CreateReview("CREATE", resource), CancellationToken.None);

        _ = response.Response.Should().NotBeNull();
        _ = response.Response.Allowed.Should().BeFalse();
        _ = response.Response.Status!.Message.Should().Be(
            "spec.target.ingress.service is not allowed by this operator. Allowed modes are Disabled, ConfiguredTargetOnly, or Any.");
    }

    [Fact]
    public async Task ValidateAsyncShouldRejectRateLimitedHostnameWhenZoneMappingIsMissing()
    {
        var service = CreateService(routingConfigure: options => options.SecurityPoliciesEnabled = true);
        var resource = CreateResource("public", "public-tunnel", "whoami.example.com");
        resource.Spec.Cloudflare = new CloudflareRouteSpec
        {
            Security = new CloudflareSecuritySpec
            {
                RateLimit = new CloudflareRateLimitSpec
                {
                    Enabled = true,
                    Rules =
                    [
                        new CloudflareRateLimitRuleSpec
                        {
                            Name = "api",
                            PathPrefix = "/",
                            RequestsPerPeriod = 10,
                            PeriodSeconds = 10,
                            Action = "block",
                        },
                    ],
                },
            },
        };

        var response = await service.ValidateAsync(CreateReview("CREATE", resource), CancellationToken.None);

        _ = response.Response.Should().NotBeNull();
        _ = response.Response.Allowed.Should().BeFalse();
        _ = response.Response.Status!.Message.Should().Be(
            "No Cloudflare zone is configured for hostname 'whoami.example.com'. Configure CloudflareTunnel:ZoneMappings or the legacy CloudflareTunnel:ZoneId.");
    }

    [Fact]
    public async Task ValidateAsyncShouldRejectRateLimitPeriodWhenUnsupported()
    {
        var service = CreateService(
            routingConfigure: options => options.SecurityPoliciesEnabled = true,
            cloudflareConfigure: options =>
            {
                options.ZoneMappings.Add(new CloudflareZoneMapping
                {
                    HostnameSuffix = "example.com",
                    ZoneId = "zone-1",
                });
            });
        var resource = CreateResource("public", "public-tunnel", "whoami.example.com");
        resource.Spec.Cloudflare = new CloudflareRouteSpec
        {
            Security = new CloudflareSecuritySpec
            {
                RateLimit = new CloudflareRateLimitSpec
                {
                    Enabled = true,
                    Rules =
                    [
                        new CloudflareRateLimitRuleSpec
                        {
                            Name = "api",
                            PathPrefix = "/",
                            RequestsPerPeriod = 10,
                            PeriodSeconds = 60,
                            Action = "block",
                        },
                    ],
                },
            },
        };

        var response = await service.ValidateAsync(CreateReview("CREATE", resource), CancellationToken.None);

        _ = response.Response.Should().NotBeNull();
        _ = response.Response.Allowed.Should().BeFalse();
        _ = response.Response.Status!.Message.Should().Be(
            "spec.cloudflare.security.rateLimit.rules[].periodSeconds value '60' is not supported by this operator's current Cloudflare rate-limit entitlement contract. Supported values: 10.");
    }


    [Fact]
    public async Task ValidateAsyncShouldRejectRateLimitExpressionWithUnsupportedBotScoreIdentifier()
    {
        var service = CreateService(
            routingConfigure: options => options.SecurityPoliciesEnabled = true,
            cloudflareConfigure: options =>
            {
                options.ZoneMappings.Add(new CloudflareZoneMapping
                {
                    HostnameSuffix = "example.com",
                    ZoneId = "zone-1",
                });
            });
        var resource = CreateResource("public", "public-tunnel", "whoami.example.com");
        resource.Spec.Cloudflare = new CloudflareRouteSpec
        {
            Security = new CloudflareSecuritySpec
            {
                RateLimit = new CloudflareRateLimitSpec
                {
                    Enabled = true,
                    Rules =
                    [
                        new CloudflareRateLimitRuleSpec
                        {
                            Name = "api",
                            Expression = "cf.client.bot_score < 1",
                            RequestsPerPeriod = 10,
                            PeriodSeconds = 10,
                            Action = "block",
                        },
                    ],
                },
            },
        };

        var response = await service.ValidateAsync(CreateReview("CREATE", resource), CancellationToken.None);

        _ = response.Response.Should().NotBeNull();
        _ = response.Response.Allowed.Should().BeFalse();
        _ = response.Response.Status!.Message.Should().Be(
            "spec.cloudflare.security.rateLimit.rules[].expression uses unsupported identifier 'cf.client.bot_score' for Cloudflare http_ratelimit rulesets. Use pathPrefix-based matching or an expression limited to hostname/path predicates supported by that phase.");
    }
    private static TunnelPublicHostnameAdmissionService CreateService(
        Action<RoutingOperatorOptions>? routingConfigure = null,
        Action<CloudflareTunnelOptions>? cloudflareConfigure = null)
    {
        var routingOptions = new RoutingOperatorOptions
        {
            OwnershipTag = "promethix-cloudflare-tunnel-operator",
        };
        routingConfigure?.Invoke(routingOptions);

        var cloudflareOptions = new CloudflareTunnelOptions();
        cloudflareConfigure?.Invoke(cloudflareOptions);

        var managedValidator = new ManagedTunnelPublicHostnameValidator(
            Options.Create(new KubernetesOperatorOptions
            {
                ManagedClassName = "public",
                ManagedTunnelName = "public-tunnel",
                ManagedIngressClassName = "traefik-cloudflare-tunnel",
                IngressTargetUrl = new Uri("https://traefik-cloudflare-tunnel.edge-system.svc.cluster.local"),
                IngressServiceOverrideMode = nameof(IngressServiceOverrideMode.ConfiguredTargetOnly),
                ManagedFinalizerName = "edge.promethix.net/tunnelpublichostname-protection",
                OwnershipConfigMapNamespace = "edge-system",
                OwnershipConfigMapName = "promethix-cloudflare-tunnel-operator-ownership",
            }),
            Options.Create(routingOptions),
            new CloudflareZoneResolver(Options.Create(cloudflareOptions)),
            new AcceptingHostnameOwnershipValidator(),
            new AcceptingIngressTargetValidator());

        return new TunnelPublicHostnameAdmissionService(managedValidator);
    }

    private static AdmissionReview CreateReview(string operation, TunnelPublicHostnameCustomResource resource)
    {
        return new AdmissionReview
        {
            Request = new AdmissionRequest
            {
                Uid = "123",
                Operation = operation,
                Object = JsonSerializer.SerializeToElement(resource),
            },
        };
    }

    private static TunnelPublicHostnameCustomResource CreateResource(string className, string tunnelName, string hostname)
    {
        return new TunnelPublicHostnameCustomResource
        {
            Metadata = new k8s.Models.V1ObjectMeta
            {
                Name = "whoami-public",
                NamespaceProperty = "demo",
            },
            Spec = new TunnelPublicHostnameSpec
            {
                ClassName = className,
                Hostname = hostname,
                TunnelRef = new TunnelReferenceSpec
                {
                    Name = tunnelName,
                },
            },
        };
    }

    private sealed class AcceptingHostnameOwnershipValidator : IHostnameOwnershipValidator
    {
        public Task ValidateAsync(TunnelPublicHostnameCustomResource resource, CancellationToken cancellationToken)
        {
            return Task.CompletedTask;
        }
    }

    private sealed class AcceptingIngressTargetValidator : IIngressTargetValidator
    {
        public Task ValidateAsync(
            TunnelPublicHostnameCustomResource resource,
            TunnelIngressTargetSpec ingress,
            CancellationToken cancellationToken)
        {
            return Task.CompletedTask;
        }
    }
}

