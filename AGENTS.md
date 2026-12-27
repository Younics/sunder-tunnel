# Sunder Tunnel

- Keep this public repository limited to the standalone relay, protocol,
  loopback tests and generic self-hosting documentation. Use reserved
  `companion.invalid` names in examples and fixtures.
- Keep CI, release and deployment pipelines, infrastructure, operator addresses,
  credentials, certificates and operational procedures outside this repository.
- Keep pairing, authorization, device state and application data at the endpoints.
  Do not add dependencies on a Host, key vault or sibling checkout.
- Follow the locked restore, tests and publish commands in `README.md`. Test wire
  changes against a matching Core client. Never log credentials or request paths.
- Start from `origin/main`, push a `feat/`, `fix/` or `chore/` branch and open
  a PR to `main`. Preserve unrelated work and clean up merged branches.
