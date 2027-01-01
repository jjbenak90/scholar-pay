# Changelog

## [1.3.0](https://github.com/jjbenak90/scholar-pay/compare/v1.2.0...v1.3.0) (2027-01-01)


### Features

* **mcp:** add DemoTokenAuthHandler and Polly-resilient Billing and Reconciliation HTTP clients ([0532cd5](https://github.com/jjbenak90/scholar-pay/commit/0532cd5748490ccc95ed714dd88bab1a1bc792d8))
* **mcp:** add OpsMcp domain models, options, validation, trace links, and chaos presets ([c4a3df6](https://github.com/jjbenak90/scholar-pay/commit/c4a3df6f9875ca88f363d44e315480b014d900a5))


### Code Refactoring

* **billing:** move IPaymentStatusClient to Abstractions and split inline consumers, options, and service types ([a91c78f](https://github.com/jjbenak90/scholar-pay/commit/a91c78f45df4f29e58429a4ce93944892ee6f383))
* **gateway:** extract inline response, domain, and service types into dedicated files ([e90e6d0](https://github.com/jjbenak90/scholar-pay/commit/e90e6d0dbdf06366e3c54f763bb913414f279066))
* **mcp:** extract inline controller response and domain helper types into dedicated files ([7a49f7c](https://github.com/jjbenak90/scholar-pay/commit/7a49f7cc789f39fddb1525ebe1be59f107db7b57))
* **reconciliation:** split inline consumers, response models, options, and service types into dedicated files ([756e638](https://github.com/jjbenak90/scholar-pay/commit/756e63842577a8d665c0a82d932f9f945d66dbca))
* **shared:** split JwtAuth and ChaosBounds into one type per file ([a32a78d](https://github.com/jjbenak90/scholar-pay/commit/a32a78d01881c068991a70195f3c1c902e4ca409))
* **worker:** move IGatewayClient to Abstractions and split inline consumer and service types ([90e0122](https://github.com/jjbenak90/scholar-pay/commit/90e0122c7e5126f694305c0c01c8902bd5b0eb8e))

## [1.2.0](https://github.com/jjbenak90/scholar-pay/compare/v1.1.1...v1.2.0) (2027-01-01)


### Features

* **mcp:** scaffold minimal ScholarPay.Ops.Mcp dual-transport host shell ([49f4358](https://github.com/jjbenak90/scholar-pay/commit/49f4358d244732a2b30506c7c52772e9fb653dd7))

## [1.1.1](https://github.com/jjbenak90/scholar-pay/compare/v1.1.0...v1.1.1) (2026-12-31)


### Bug Fixes

* **infra:** restore LTS container base images and ignore breaking major runtime bumps in Dependabot ([d381bbb](https://github.com/jjbenak90/scholar-pay/commit/d381bbb446ab3661b98107f939e1b134c710cc84))


### Documentation

* **readme:** add CD, CodeQL, and Release Please badges and document GHCR supply-chain security ([a0e4d98](https://github.com/jjbenak90/scholar-pay/commit/a0e4d983dafd1a1cea4f43d832c4d1fa8db82485))

## [1.1.0](https://github.com/jjbenak90/scholar-pay/compare/v1.0.0...v1.1.0) (2026-12-31)


### Features

* **billing:** add domain validation rules for plans and payment methods ([80d5a20](https://github.com/jjbenak90/scholar-pay/commit/80d5a20c29a0dee52df88643e68d55fd83b19c2a))
* **billing:** add enrollments, autopay, and payment method controllers ([8cdf0f3](https://github.com/jjbenak90/scholar-pay/commit/8cdf0f3a04c7816bb856b5ccb4f6bfbbc2a70768))
* **billing:** add idempotent PaymentSubmissionService and transactional outbox ([b31ebc6](https://github.com/jjbenak90/scholar-pay/commit/b31ebc608636a6934bd391dc7a4dc76f55afc33b))
* **billing:** add institutions and payment plan template controllers ([5b6d043](https://github.com/jjbenak90/scholar-pay/commit/5b6d0430c03bd47425770f6429b75b760a7e7fc5))
* **billing:** add MassTransit RabbitMQ wiring and OutboxPublisherService ([7a4f647](https://github.com/jjbenak90/scholar-pay/commit/7a4f647b9c1e67116ee7190959e5ff60ee834866))
* **billing:** add MongoDB context, unique indexes, and demo seeder ([cbb7dbb](https://github.com/jjbenak90/scholar-pay/commit/cbb7dbb524332b147906d9396d26cb0b65f830a4))
* **billing:** add PaymentsController and AutopayController Web API endpoints ([9a7486d](https://github.com/jjbenak90/scholar-pay/commit/9a7486dfd17bfd07f7dd560ebb2e92163e73a4d3))
* **billing:** add pure domain models, installment calculator, and request hasher ([b951c6b](https://github.com/jjbenak90/scholar-pay/commit/b951c6bc3b3fbae1ffedef4b4740f3db2169cc2a))
* **billing:** add SignalR PaymentStatusHub and payment outcome consumers ([2e713cc](https://github.com/jjbenak90/scholar-pay/commit/2e713cc752d76829204b1c4b9d69b1b6ff98252b))
* **billing:** wire OpenAPI, CORS, JWT auth, and AuthController ([1627ec2](https://github.com/jjbenak90/scholar-pay/commit/1627ec2d2caa66c28133bfe1bded8b5823ca1e03))
* **gateway:** add charge processor, HMAC webhook emitter, and ChargesController ([7e6ad65](https://github.com/jjbenak90/scholar-pay/commit/7e6ad653e5a75b79710d8100f1a9814072ac01f5))
* **gateway:** add live ChaosConfigStore and ChaosController Web API ([925e079](https://github.com/jjbenak90/scholar-pay/commit/925e07955f7d1788f3cf8ccbc2726305d3d6cfeb))
* **observability:** add free Grafana LGTM OTLP override, dashboard, and alert rules ([d784635](https://github.com/jjbenak90/scholar-pay/commit/d784635e4cbdf93e22fb22d8f6e9364517db8deb))
* **observability:** add OpenTelemetry and Serilog OTLP wiring across services ([63e4b5b](https://github.com/jjbenak90/scholar-pay/commit/63e4b5ba3a0e460de59a0d2154f9d3e9a7087c93))
* **reconciliation:** add domain models, pure ReconciliationMatcher engine, and theory/property unit tests ([86b9ebf](https://github.com/jjbenak90/scholar-pay/commit/86b9ebfa842ac994e53b9a0131b0e758c383e937))
* **reconciliation:** add HMAC-verified settlement WebhooksController with WebhookId deduplication ([001a318](https://github.com/jjbenak90/scholar-pay/commit/001a318fb11f210c84ba669903a00a8473042afc))
* **reconciliation:** add MongoDB context, dedicated MassTransit ledger consumers, and readiness probe ([8e7f552](https://github.com/jjbenak90/scholar-pay/commit/8e7f552662c01d9dbec0afb80b3612dd799ccfc5))
* **reconciliation:** add triage, immutable audit, and admin chaos proxy APIs with full E2E coverage ([993c32b](https://github.com/jjbenak90/scholar-pay/commit/993c32b1e5b9847441eb21acae8fd7914f620689))
* **security:** add RFC 7807 ProblemDetails, security headers, 1MB body limit, and Mongo readiness probe ([cd05b41](https://github.com/jjbenak90/scholar-pay/commit/cd05b41ae44f33e9a6d62eb817e5ea3978a1ea50))
* **shared:** add cross-service event, gateway, and chaos contracts ([020cbf2](https://github.com/jjbenak90/scholar-pay/commit/020cbf222a4ab0ad32ea918bf3dca8e802d001b3))
* **shared:** add JWT demo authentication and role authorization helpers ([2b36707](https://github.com/jjbenak90/scholar-pay/commit/2b367076258310202985da6c4e759176c84db140))
* **shared:** add PiiRedactor and constant-time HMAC WebhookSigner ([826bce8](https://github.com/jjbenak90/scholar-pay/commit/826bce898c47b543243a51824b50ac4145dada58))
* **web:** add accessible app shell, persona switcher, routing, and live announcer ([95a973a](https://github.com/jjbenak90/scholar-pay/commit/95a973a4fdf149105ce43df9cac0b82dfde25d18))
* **web:** add accessible DrawerComponent primitive staged for accessible-ui-primitives ([ba6e0aa](https://github.com/jjbenak90/scholar-pay/commit/ba6e0aac660a0669e43365dcbfc5af4e67659fc4))
* **web:** add admin chaos simulator hub and fix family portal aria-busy speech ([dbb472f](https://github.com/jjbenak90/scholar-pay/commit/dbb472f85b3ead67450d87d8026ef30887efedce))
* **web:** add audited replay, resolve, and dismiss triage actions to diff drawer ([6649c17](https://github.com/jjbenak90/scholar-pay/commit/6649c173f2fba21ea4609f245143ca6cd8446755))
* **web:** add AuthService, JWT and Idempotency-Key interceptors, and adminGuard ([9a11f19](https://github.com/jjbenak90/scholar-pay/commit/9a11f19f5469a802596d387790fc5685182f4487))
* **web:** add BillingApiService, ReconciliationApiService, and SignalR PaymentRealtimeService ([dd99bae](https://github.com/jjbenak90/scholar-pay/commit/dd99baefe4e2b89a6d939bb3b4145c7604ac3249))
* **web:** add immutable audit trail table to reconciliation hub ([ebb2b3d](https://github.com/jjbenak90/scholar-pay/commit/ebb2b3d50afb76b1b386bb2358ceb9392b641986))
* **web:** add PrettyJsonPipe and read-only reconciliation diff drawer ([3cf1f93](https://github.com/jjbenak90/scholar-pay/commit/3cf1f9366abc83fd63a541f708a054ad4edd50eb))
* **web:** add primitives staging boundary, StatusBadgeComponent, domain models, and CentsPipe ([8174c4b](https://github.com/jjbenak90/scholar-pay/commit/8174c4b75f13217a7bedf3380f7fee03bcbacf0d))
* **web:** add read-only reconciliation exception queue table ([c56964f](https://github.com/jjbenak90/scholar-pay/commit/c56964f8b19549ee4a6648ae37480ed3ecdd3346))
* **web:** add status, type, and payment ID filters to exception queue ([e9fdc84](https://github.com/jjbenak90/scholar-pay/commit/e9fdc849109fbe97560b9c8636f76bb425166aa3))
* **web:** build Admin Plans and Autopay Operations portal ([82620d8](https://github.com/jjbenak90/scholar-pay/commit/82620d8e82d5eb137945faafb3fb37cd2885281d))
* **web:** build Family Tuition Portal and ToggleSwitch accessible primitive ([991751d](https://github.com/jjbenak90/scholar-pay/commit/991751db46e9030250a743f64c924250cb681712))
* **worker:** add MassTransit payment consumer, DLQ fault handler, and autopay scheduler ([61b01fe](https://github.com/jjbenak90/scholar-pay/commit/61b01fe120cba64123c6a5bf6af53b2b64bf8555))
* **worker:** add Polly-resilient GatewayHttpClient in Payments.Worker ([55a0bcf](https://github.com/jjbenak90/scholar-pay/commit/55a0bcf43e608eb29255af3377b15fafeeb77859))


### Bug Fixes

* **billing:** enforce atomic installment locking and tenant-scoped idempotency with concurrency stress suite ([e463e0d](https://github.com/jjbenak90/scholar-pay/commit/e463e0d5ee5a3aaad20873236da34556d0068de5))
* **billing:** guard terminal payment transitions, make replays transactional, and add live SignalR hub suite ([aa0c4a7](https://github.com/jjbenak90/scholar-pay/commit/aa0c4a738d37aa3a6208d4dde7189063f235ae43))
* **billing:** harden installment math, length-prefixed idempotency hashing, and token-type validation ([f086a6a](https://github.com/jjbenak90/scholar-pay/commit/f086a6a88db609df717b1e7b68cb46a25dc605f9))
* **billing:** harden PCI, cross-payer IDOR, default-method, and seeder invariants with MongoDB security suite ([3d997e7](https://github.com/jjbenak90/scholar-pay/commit/3d997e7e97fac5b001d5b8ea1745d1086debfffb))
* **billing:** quarantine outbox poison pills, guard MassTransit shutdown, and add ADR-0001 outbox suite ([1869056](https://github.com/jjbenak90/scholar-pay/commit/18690567fc13c7df464a8c7d0239019e602836d6))
* **billing:** resolve MongoOptions lazily so test overrides skip startup init ([9c13450](https://github.com/jjbenak90/scholar-pay/commit/9c13450d5d70b47e335eb53e97d8dca94029ddf8))
* **ci:** resolve RabbitMQ healthcheck race, patch web image CVEs, and stabilize SLSA attestations ([3cd13f2](https://github.com/jjbenak90/scholar-pay/commit/3cd13f28da8754eaf58851faad2396bcf8c2d1c1))
* **ci:** switch backend coverage from coverlet.msbuild to coverlet.collector ([7c2260e](https://github.com/jjbenak90/scholar-pay/commit/7c2260e5adcb2b166d2c684ba247e2e0ac2a95ca))
* **gateway:** track in-flight webhooks for graceful drain and add Gateway.Mock theories and HTTP/HMAC tests ([b3f2547](https://github.com/jjbenak90/scholar-pay/commit/b3f2547caea6a15275deb6887ef7ff4aa858e187))
* **security:** fix SignalR hub auth prefix, pin HS256, harden PiiRedactor, and add exhaustive security theories ([178367f](https://github.com/jjbenak90/scholar-pay/commit/178367fddb95ba930942740f5a590d6fcce3caba))
* **web:** honor prefers-reduced-motion without !important and stabilize WebKit axe contrast audits ([09304ab](https://github.com/jjbenak90/scholar-pay/commit/09304abb2c2605d71622ffe27b6dedfec82f0303))
* **worker:** record outage latency telemetry in GatewayHttpClient and add Polly resilience theories ([bea8abb](https://github.com/jjbenak90/scholar-pay/commit/bea8abb652d76180def59e506d1e1661d8e956ef))


### Code Refactoring

* **api:** standardize HTTP services and docs on Web API controllers ([2340d85](https://github.com/jjbenak90/scholar-pay/commit/2340d857ab40d52d987d62bba9881a11d8f1ac6c))
* **time:** inject TimeProvider into JwtTokenService and AutopaySchedulerService with FakeTimeProvider theories ([485ebbb](https://github.com/jjbenak90/scholar-pay/commit/485ebbbeeed0d35847758d3836c717b5a86c3158))
* **web:** adopt uiScrollableRegion on ChaosReconciliationHubComponent tables ([d946358](https://github.com/jjbenak90/scholar-pay/commit/d946358fe12613e5fe3ddc1f90f0c8a8d2b3c872))
* **web:** extract InstitutionTypePipe and PluralizePipe and reuse signed CentsPipe ([04decd8](https://github.com/jjbenak90/scholar-pay/commit/04decd83801ebb7e0af24a4006ab73f3a4a1c337))


### Documentation

* **agents:** add repository engineering guardrails and conventions ([87fb500](https://github.com/jjbenak90/scholar-pay/commit/87fb5008f80c80660edb7ba749c4ab1ef5b6253c))
* **agents:** enforce theory-driven test datasets and mandatory commit bodies in AGENTS.md ([4870b73](https://github.com/jjbenak90/scholar-pay/commit/4870b732ab80ce61b4d8c7619f55fe1ad02dd8cf))
* **architecture:** add ADRs and production incident triage runbook ([2b9ddad](https://github.com/jjbenak90/scholar-pay/commit/2b9ddad25b92e01119fd3e2bef4f300707cb96fd))
* **billing:** add XML documentation comments to AutopayController ([ccabbe5](https://github.com/jjbenak90/scholar-pay/commit/ccabbe53d262c543fa03fba72dc3fe457939ee30))
* **billing:** add XML documentation comments to Billing HealthController ([c52774e](https://github.com/jjbenak90/scholar-pay/commit/c52774e3ff46131b2fa44b010d016fb47d472ea7))
* **billing:** add XML documentation comments to EnrollmentsController ([cc834ba](https://github.com/jjbenak90/scholar-pay/commit/cc834ba82425b56b7a116d27ecfdc7e3a804326a))
* **billing:** add XML documentation comments to InstitutionsController ([b83c5d6](https://github.com/jjbenak90/scholar-pay/commit/b83c5d6075f3d9158a0048ebe93336df85187241))
* **billing:** add XML documentation comments to PaymentMethodsController ([3815758](https://github.com/jjbenak90/scholar-pay/commit/3815758e867dcc384a434c4e49f881693ebeee36))
* **billing:** add XML documentation comments to PaymentsController ([d879ea9](https://github.com/jjbenak90/scholar-pay/commit/d879ea9ac8b8479b62b9cc50fbcddf1dd62b607a))
* **billing:** add XML documentation comments to PlansController ([173d2ff](https://github.com/jjbenak90/scholar-pay/commit/173d2ffe0737a50436a525a8ce1e26fbf2aad9c3))
* **billing:** add XML documentation to AuthController and configure DotRush solution loading ([0e5b763](https://github.com/jjbenak90/scholar-pay/commit/0e5b7632a3c938c19e09d87fabecd2307ee86ee8))
* **gateway:** add XML documentation comments to ChaosController ([17c7f84](https://github.com/jjbenak90/scholar-pay/commit/17c7f845858a0a32960adf4d19b43e3f658dc99c))
* **gateway:** add XML documentation comments to ChargesController ([61972ee](https://github.com/jjbenak90/scholar-pay/commit/61972ee4505bf39888ed8a87e068df6824657b77))
* **gateway:** add XML documentation comments to Gateway HealthController ([2a4ec2d](https://github.com/jjbenak90/scholar-pay/commit/2a4ec2d69a4fa3b76e232bc89e6fb63fdb7a7cdf))
* **readme:** add comprehensive root README with architecture, API reference, observability, demo script, and next steps ([d9ad68b](https://github.com/jjbenak90/scholar-pay/commit/d9ad68be6e2118099adf98ff41d0b32203cde8c2))
* **reconciliation:** add XML documentation comments to AdminChaosController ([e3fc523](https://github.com/jjbenak90/scholar-pay/commit/e3fc52397fb266c65811a4ef83cad2bfe401bd9e))
* **reconciliation:** add XML documentation comments to AuditController ([753885f](https://github.com/jjbenak90/scholar-pay/commit/753885fd4bb267c3afad1a47f94710c38df43408))
* **reconciliation:** add XML documentation comments to Reconciliation HealthController ([25ccd45](https://github.com/jjbenak90/scholar-pay/commit/25ccd45662834bffc539be55cbb9b9725764f7d6))
* **reconciliation:** add XML documentation comments to ReconciliationController ([4f08e82](https://github.com/jjbenak90/scholar-pay/commit/4f08e824b340c3ecd4f86c2559e7944f002d4edf))
* **reconciliation:** add XML documentation comments to WebhooksController ([a4ebecd](https://github.com/jjbenak90/scholar-pay/commit/a4ebecd756cc8d49b0628be53905ccddbd0d8e5d))


### CI/CD & Infrastructure

* **cd:** add 5-service container matrix build, Trivy scan, GHCR publish, and SLSA attestation ([a6ad341](https://github.com/jjbenak90/scholar-pay/commit/a6ad341893fd7cfd25fea9f1052e93a19afaa004))
* **deps:** add grouped multi-ecosystem Dependabot configuration ([bf14790](https://github.com/jjbenak90/scholar-pay/commit/bf147909097cc4e48c1998b9eab6f74e43895661))
* **infra:** add local Docker Compose stack and GitHub Actions workflows ([36703de](https://github.com/jjbenak90/scholar-pay/commit/36703ded659449df2614fdc3ce1447947cd652ec))
* **infra:** validate Grafana Compose override and add live 8-container smoke test ([f171703](https://github.com/jjbenak90/scholar-pay/commit/f171703c2fafff92094a5756a33d5aa0976c7c55))
* **perf:** add NuGet and Playwright caching and inline TRX backend test reports ([1a99f10](https://github.com/jjbenak90/scholar-pay/commit/1a99f10301a9dd1dbff252cab286b36c4644716a))
* **release:** add release-please SemVer automation, PR template, and CODEOWNERS ([65e89a7](https://github.com/jjbenak90/scholar-pay/commit/65e89a77cbf7c3f69fb49227b5a05bfb8c24de85))
* **security:** add CodeQL SAST workflow and pin all GitHub Actions to commit SHAs ([9b404f2](https://github.com/jjbenak90/scholar-pay/commit/9b404f28b0881c42c56c354cb4f3f3f04eb6e1f7))
* **testing:** add Stryker.NET mutation testing harness and CI job ([bc552b3](https://github.com/jjbenak90/scholar-pay/commit/bc552b31b0aac5aff40004e9a7e419ea64133f37))
* **testing:** enforce backend coverage gates, NuGetAudit, and CI diagnostics ([0a23fc5](https://github.com/jjbenak90/scholar-pay/commit/0a23fc5b8c4bd788e4212c8d6d378ac150822426))
