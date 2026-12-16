# Flux Example

These manifests show one way to deploy the operator with Flux using the public Promethix Labs Helm repository.

Start here if you want a simple Flux deployment:

With Flux installed in `flux-system`, run these commands from the repository root.

1. Create the operator namespace with `kubectl apply -f examples/flux/namespace.yaml`.
2. Provision the Secret in that namespace using your secret manager or the [Quick Start Secret command](../../README.md#quick-start). The example Secret lists the required keys and is excluded from the bundle.
3. Apply the starter with `kubectl apply -k examples/flux`, or point your Flux Kustomization at that directory.
4. Inspect readiness with `kubectl -n cloudflare-tunnel-operator-system get helmrelease cloudflare-tunnel-operator`.

They are intentionally generic. Replace:

- Cloudflare account, tunnel, and token values
- namespace names
- ingress target service URL
- image tag, if you want to override the chart `appVersion`

The starter pins stable chart `1.2.2` and uses its matching image. The starter begins in dry-run and sets `CreateUpdateOnly` with both deletion limits at zero. Follow the [write-enable steps](../../README.md#enable-writes) when you are ready, applying the values in your HelmRelease.

After Flux reports the HelmRelease ready, follow the [test app and dry-run steps](../../README.md#create-a-test-app). The shared demo namespace and sample hostnames match the starter allowlist.

Files:

- `namespace.yaml`
- `cloudflare-secret.example.yaml`
- `helmrepository.yaml`
- `helmrelease.yaml`
- `helmrelease.shared-cluster.yaml`
- `kustomization.yaml`

Do not commit real Cloudflare credentials in plain text. Use SOPS, External Secrets, Vault Secrets Operator, or another secret management approach for production.

`helmrelease.yaml` is the simpler baseline example. It is the best starting point for most users.

`helmrelease.shared-cluster.yaml` shows a stricter shared-cluster posture:

- namespace hostname policy enabled
- operator-wide hostname suffix allowlist enabled
- cross-namespace direct targets disabled
- destructive Cloudflare mutations blocked by default
- webhook enabled with cert-manager-backed TLS and initial failure policy `Ignore`. After confirming certificate readiness and an admission denial, set the policy to `Fail` in Git
- ingress service override mode set to `ConfiguredTargetOnly`, so only the approved shared ingress target is accepted
- dedicated webhook TLS secret name, so webhook cert rotation can be managed explicitly

If you are new to the operator, get `helmrelease.yaml` working first, then move to `helmrelease.shared-cluster.yaml` only if you need the additional controls.
