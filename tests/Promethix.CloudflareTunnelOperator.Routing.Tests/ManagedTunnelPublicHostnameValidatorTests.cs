using FluentAssertions;
using Microsoft.Extensions.Options;
using Promethix.CloudflareTunnelOperator.Routing.Application;
using Promethix.CloudflareTunnelOperator.Routing.Integrations.Cloudflare;
using Promethix.CloudflareTunnelOperator.Routing.Integrations.Kubernetes;

namespace Promethix.CloudflareTunnelOperator.Routing.Tests;

public sealed class ManagedTunnelPublicHostnameValidatorTests
{
    [Fact]
    public async Task ValidateAsyncAllowsHostnameWithinOperatorSuffixes()
    {
        var validator = CreateValidator(options =>
        {
            options.AllowedHostnameSuffixes = "apps.example.com, internal.example.com";
        });

        var resource = CreateIngressResource("whoami.apps.example.com");

        var act = () => validator.ValidateAsync(resource, CancellationToken.None);

        _ = await act.Should().NotThrowAsync();
    }

    [Fact]
    public async Task ValidateAsyncRejectsHostnameOutsideOperatorSuffixes()
    {
        var validator = CreateValidator(options =>
        {
            options.AllowedHostnameSuffixes = "apps.example.com";
        });

        var resource = CreateIngressResource("whoami.other.example.net");

        var act = () => validator.ValidateAsync(resource, CancellationToken.None);

        var exception = await act.Should().ThrowAsync<InvalidOperationException>();
        _ = exception.Which.Message.Should().Be(
            "Hostname 'whoami.other.example.net' is not permitted by operator policy. Allowed suffixes: apps.example.com.");
    }

    [Fact]
    public async Task ValidateAsyncAllowsHostnameWhenOperatorSuffixMatches()
    {
        var validator = CreateValidator(options =>
        {
            options.AllowedHostnameSuffixes = "apps.example.com";
        });

        var resource = CreateIngressResource("service.apps.example.com");

        var act = () => validator.ValidateAsync(resource, CancellationToken.None);

        _ = await act.Should().NotThrowAsync();
    }

    [Fact]
    public async Task ValidateAsyncAllowsConfiguredIngressTargetOverrideWhenModeIsConfiguredTargetOnly()
    {
        var validator = CreateValidator(options =>
        {
            options.IngressTargetUrl = new Uri("https://traefik-cloudflare-tunnel.edge-system.svc.cluster.local:443");
            options.IngressServiceOverrideMode = nameof(IngressServiceOverrideMode.ConfiguredTargetOnly);
        });

        var resource = CreateIngressResource(
            "whoami.apps.example.com",
            new TunnelIngressServiceTargetSpec
            {
                Name = "traefik-cloudflare-tunnel",
                Namespace = "edge-system",
                Port = 443,
                Scheme = "https",
            });

        var act = () => validator.ValidateAsync(resource, CancellationToken.None);

        _ = await act.Should().NotThrowAsync();
    }

    [Fact]
    public async Task ValidateAsyncRejectsArbitraryIngressTargetOverrideWhenModeIsConfiguredTargetOnly()
    {
        var validator = CreateValidator(options =>
        {
            options.IngressTargetUrl = new Uri("https://traefik-cloudflare-tunnel.edge-system.svc.cluster.local:443");
            options.IngressServiceOverrideMode = nameof(IngressServiceOverrideMode.ConfiguredTargetOnly);
        });

        var resource = CreateIngressResource(
            "whoami.apps.example.com",
            new TunnelIngressServiceTargetSpec
            {
                Name = "other-ingress",
                Namespace = "edge-system",
                Port = 443,
                Scheme = "https",
            });

        var act = () => validator.ValidateAsync(resource, CancellationToken.None);

        var exception = await act.Should().ThrowAsync<InvalidOperationException>();
        _ = exception.Which.Message.Should().Be(
            "spec.target.ingress.service is not allowed by this operator. Allowed modes are Disabled, ConfiguredTargetOnly, or Any.");
    }

    [Fact]
    public async Task ValidateAsyncAllowsAnyOverrideWhenLegacyBooleanIsEnabled()
    {
        var validator = CreateValidator(options =>
        {
            options.AllowIngressServiceOverride = true;
            options.IngressServiceOverrideMode = nameof(IngressServiceOverrideMode.Disabled);
        });

        var resource = CreateIngressResource(
            "whoami.apps.example.com",
            new TunnelIngressServiceTargetSpec
            {
                Name = "other-ingress",
                Namespace = "edge-system",
                Port = 443,
                Scheme = "https",
            });

        var act = () => validator.ValidateAsync(resource, CancellationToken.None);

        _ = await act.Should().NotThrowAsync();
    }

    [Fact]
    public async Task ValidateAsyncRejectsRateLimitedHostnameWithoutZoneMapping()
    {
        var validator = CreateValidator(routingConfigure: options => options.SecurityPoliciesEnabled = true);
        var resource = CreateIngressResource("whoami.apps.example.com");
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

        var act = () => validator.ValidateAsync(resource, CancellationToken.None);

        var exception = await act.Should().ThrowAsync<InvalidOperationException>();
        _ = exception.Which.Message.Should().Be(
            "No Cloudflare zone is configured for hostname 'whoami.apps.example.com'. Configure CloudflareTunnel:ZoneMappings or the legacy CloudflareTunnel:ZoneId.");
    }

    [Fact]
    public async Task ValidateAsyncAllowsRateLimitedHostnameWhenZoneMappingMatches()
    {
        var validator = CreateValidator(
            routingConfigure: options => options.SecurityPoliciesEnabled = true,
            cloudflareConfigure: options =>
            {
                options.ZoneMappings.Add(new CloudflareZoneMapping
                {
                    HostnameSuffix = "apps.example.com",
                    ZoneId = "zone-1",
                });
            });

        var resource = CreateIngressResource("whoami.apps.example.com");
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

        var act = () => validator.ValidateAsync(resource, CancellationToken.None);

        _ = await act.Should().NotThrowAsync();
    }

    [Fact]
    public async Task ValidateAsyncRejectsRateLimitedHostnameWhenPeriodIsUnsupported()
    {
        var validator = CreateValidator(
            routingConfigure: options => options.SecurityPoliciesEnabled = true,
            cloudflareConfigure: options =>
            {
                options.ZoneMappings.Add(new CloudflareZoneMapping
                {
                    HostnameSuffix = "apps.example.com",
                    ZoneId = "zone-1",
                });
            });

        var resource = CreateIngressResource("whoami.apps.example.com");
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

        var act = () => validator.ValidateAsync(resource, CancellationToken.None);

        var exception = await act.Should().ThrowAsync<InvalidOperationException>();
        _ = exception.Which.Message.Should().Be(
            "spec.cloudflare.security.rateLimit.rules[].periodSeconds value '60' is not supported by this operator's current Cloudflare rate-limit entitlement contract. Supported values: 10.");
    }


    [Fact]
    public async Task ValidateAsyncRejectsRateLimitExpressionWithUnsupportedBotScoreIdentifier()
    {
        var validator = CreateValidator(
            routingConfigure: options => options.SecurityPoliciesEnabled = true,
            cloudflareConfigure: options =>
            {
                options.ZoneMappings.Add(new CloudflareZoneMapping
                {
                    HostnameSuffix = "apps.example.com",
                    ZoneId = "zone-1",
                });
            });

        var resource = CreateIngressResource("whoami.apps.example.com");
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

        var act = () => validator.ValidateAsync(resource, CancellationToken.None);

        var exception = await act.Should().ThrowAsync<InvalidOperationException>();
        _ = exception.Which.Message.Should().Be(
            "spec.cloudflare.security.rateLimit.rules[].expression uses unsupported identifier 'cf.client.bot_score' for Cloudflare http_ratelimit rulesets. Use pathPrefix-based matching or an expression limited to hostname/path predicates supported by that phase.");
    }
    private static ManagedTunnelPublicHostnameValidator CreateValidator(
        Action<KubernetesOperatorOptions>? configure = null,
        Action<RoutingOperatorOptions>? routingConfigure = null,
        Action<CloudflareTunnelOptions>? cloudflareConfigure = null)
    {
        var options = new KubernetesOperatorOptions
        {
            ManagedClassName = "public",
            ManagedTunnelName = "public-tunnel",
            ManagedIngressClassName = "traefik-cloudflare-tunnel",
            IngressTargetUrl = new Uri("https://traefik-cloudflare-tunnel.edge-system.svc.cluster.local"),
            ManagedFinalizerName = "edge.promethix.net/tunnelpublichostname-protection",
            OwnershipConfigMapNamespace = "edge-system",
            OwnershipConfigMapName = "promethix-cloudflare-tunnel-operator-ownership",
        };

        configure?.Invoke(options);

        var routingOptions = new RoutingOperatorOptions
        {
            OwnershipTag = "promethix-cloudflare-tunnel-operator",
        };
        routingConfigure?.Invoke(routingOptions);

        var cloudflareOptions = new CloudflareTunnelOptions();
        cloudflareConfigure?.Invoke(cloudflareOptions);

        return new ManagedTunnelPublicHostnameValidator(
            Options.Create(options),
            Options.Create(routingOptions),
            new CloudflareZoneResolver(Options.Create(cloudflareOptions)),
            new AcceptingHostnameOwnershipValidator(),
            new AcceptingIngressTargetValidator());
    }

    private static TunnelPublicHostnameCustomResource CreateIngressResource(
        string hostname,
        TunnelIngressServiceTargetSpec? service = null)
    {
        return new TunnelPublicHostnameCustomResource
        {
            Metadata = new k8s.Models.V1ObjectMeta
            {
                Name = "whoami-public",
                NamespaceProperty = "tenant-a",
            },
            Spec = new TunnelPublicHostnameSpec
            {
                ClassName = "public",
                Hostname = hostname,
                TunnelRef = new TunnelReferenceSpec
                {
                    Name = "public-tunnel",
                },
                Target = new TunnelTargetSpec
                {
                    Mode = "ingress",
                    Ingress = new TunnelIngressTargetSpec
                    {
                        ClassName = "traefik-cloudflare-tunnel",
                        Service = service,
                    },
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

