## Summary

<!-- Concise summary of what changed and why. -->

## Change Type

- [ ] `feat` (new feature)
- [ ] `fix` (bug fix)
- [ ] `refactor` (non-breaking refactor)
- [ ] `docs` / `ci` / `chore` / `test`

## Automated Verification Checklist

- [ ] Backend builds cleanly with warnings as errors (`dotnet build src/ScholarPay.slnx -c Release --warnaserror`)
- [ ] Backend Unit + Architecture tests pass (`ScholarPay.UnitTests` and `ScholarPay.ArchTests`)
- [ ] Backend Integration tests pass if persistence, messaging, or contracts changed (`ScholarPay.IntegrationTests`)
- [ ] Frontend checks & build pass if `apps/web/` changed (`npm run check` and `npm run build`)
- [ ] Playwright + `@axe-core/playwright` WCAG 2.2 AA suite passes if UI changed (`npm run test:e2e`)
- [ ] Docker Compose schemas validate if `infra/` changed (`docker compose -f infra/docker-compose.yml config --quiet`)

## Regulated-Payments & Accessibility Hygiene

- [ ] All money values use integer cents (`long *Cents` / `number *Cents`)
- [ ] No raw PAN, CVV, bank numbers, or unredacted PII in code, logs, or fixtures
- [ ] Mutating payment flows preserve `Idempotency-Key` and Transactional Outbox boundaries
- [ ] UI changes verified for keyboard navigation, visible focus rings, non-color state cues, and screen-reader announcements (Narrator / NVDA)

## Manual Test Plan

1. <!-- Step-by-step verification covering affected API/worker/UI/observability flows. -->
