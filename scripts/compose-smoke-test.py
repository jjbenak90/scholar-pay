#!/usr/bin/env python3
"""End-to-end Docker Compose smoke test for ScholarPay.

Boots the full 8-container ScholarPay stack (or probes an already-running stack
when --use-existing is supplied), verifies health endpoints across all HTTP
services, proves Idempotency-Key duplicate-click replay protection, waits for
asynchronous RabbitMQ -> Payments.Worker -> Gateway.Mock settlement, and
verifies HMAC-SHA256 settlement webhook reconciliation with zero open drift.
"""

from __future__ import annotations

import argparse
import json
import subprocess
import sys
import time
import urllib.error
import urllib.parse
import urllib.request
import uuid
from typing import Any

DEFAULT_COMPOSE_FILE = "infra/docker-compose.yml"
DEFAULT_WAIT_TIMEOUT_SECONDS = 180
DEFAULT_SETTLEMENT_TIMEOUT_SECONDS = 45
POLL_INTERVAL_SECONDS = 1.0
HTTP_TIMEOUT_SECONDS = 15.0
FAILURE_LOG_TAIL_LINES = 80

WEB_BASE_URL = "http://127.0.0.1:4200"
BILLING_BASE_URL = "http://127.0.0.1:5001"
RECONCILIATION_BASE_URL = "http://127.0.0.1:5002"
GATEWAY_BASE_URL = "http://127.0.0.1:5003"

HEALTH_PROBES: tuple[tuple[str, str], ...] = (
	("web", f"{WEB_BASE_URL}/healthz"),
	("billing-api", f"{BILLING_BASE_URL}/health/ready"),
	("reconciliation-api", f"{RECONCILIATION_BASE_URL}/health/ready"),
	("gateway-mock", f"{GATEWAY_BASE_URL}/health"),
)

PAYABLE_INSTALLMENT_STATUSES = frozenset({"Due", "Upcoming", "Failed"})
IDEMPOTENCY_HEADER = "Idempotency-Key"
IDEMPOTENT_REPLAY_HEADER = "X-Idempotent-Replay"
FAMILY_ROLE = "Family"
ADMIN_ROLE = "Admin"
SETTLED_STATUS = "Settled"
PAYMENT_ID_PREFIX = "PAY-"
SAFE_TOKEN_PREFIXES = ("tok_card_", "tok_ach_")


def log(message: str) -> None:
	print(f"[compose-smoke] {message}", flush=True)


def run_compose(compose_file: str, args: list[str], check: bool = True) -> subprocess.CompletedProcess[str]:
	command = ["docker", "compose", "-f", compose_file, *args]
	log(f"Running: {' '.join(command)}")
	return subprocess.run(command, check=check, text=True)


def http_request(
	method: str,
	url: str,
	*,
	headers: dict[str, str] | None = None,
	json_body: dict[str, Any] | None = None,
) -> tuple[int, dict[str, str], bytes]:
	request_headers = {"Accept": "application/json"}
	if headers:
		request_headers.update(headers)

	data: bytes | None = None
	if json_body is not None:
		data = json.dumps(json_body).encode("utf-8")
		request_headers["Content-Type"] = "application/json"

	req = urllib.request.Request(url, data=data, headers=request_headers, method=method)
	try:
		with urllib.request.urlopen(req, timeout=HTTP_TIMEOUT_SECONDS) as resp:
			response_headers = {k.lower(): v for k, v in resp.headers.items()}
			return resp.status, response_headers, resp.read()
	except urllib.error.HTTPError as exc:
		response_headers = {k.lower(): v for k, v in exc.headers.items()}
		return exc.code, response_headers, exc.read()


def http_json(
	method: str,
	url: str,
	expected_status: int,
	*,
	headers: dict[str, str] | None = None,
	json_body: dict[str, Any] | None = None,
) -> tuple[dict[str, str], Any]:
	status, resp_headers, raw = http_request(method, url, headers=headers, json_body=json_body)
	body_text = raw.decode("utf-8", errors="replace")
	if status != expected_status:
		raise RuntimeError(
			f"{method} {url} returned HTTP {status} (expected {expected_status}). Body: {body_text}"
		)
	try:
		return resp_headers, json.loads(body_text)
	except json.JSONDecodeError as exc:
		raise RuntimeError(f"{method} {url} returned invalid JSON: {body_text}") from exc


def verify_health_endpoints() -> None:
	for name, url in HEALTH_PROBES:
		status, _, raw = http_request("GET", url)
		if status != 200:
			body = raw.decode("utf-8", errors="replace")
			raise RuntimeError(f"Health probe '{name}' ({url}) returned HTTP {status}: {body}")
		log(f"Health OK: {name} -> {url}")


def fetch_demo_token(role: str) -> str:
	_, payload = http_json(
		"POST",
		f"{BILLING_BASE_URL}/api/auth/demo-token",
		expected_status=200,
		json_body={"role": role},
	)
	token = payload.get("token")
	if not isinstance(token, str) or not token:
		raise RuntimeError(f"Demo token response for role '{role}' did not include a token.")
	return token


def pick_payable_target(family_headers: dict[str, str]) -> tuple[str, int, str]:
	_, enrollments = http_json(
		"GET",
		f"{BILLING_BASE_URL}/api/enrollments",
		expected_status=200,
		headers=family_headers,
	)
	_, methods = http_json(
		"GET",
		f"{BILLING_BASE_URL}/api/payment-methods",
		expected_status=200,
		headers=family_headers,
	)

	if not isinstance(methods, list) or not methods:
		raise RuntimeError("No seeded tokenized payment methods were returned by Billing.Api.")

	token = methods[0].get("token", "")
	if not isinstance(token, str) or not token.startswith(SAFE_TOKEN_PREFIXES):
		raise RuntimeError(f"Unexpected payment method token returned: {token!r}")

	if not isinstance(enrollments, list):
		raise RuntimeError("Expected enrollments response to be a JSON array.")

	for enrollment in enrollments:
		enrollment_id = enrollment.get("id")
		installments = enrollment.get("installments", [])
		for installment in installments:
			if installment.get("status") in PAYABLE_INSTALLMENT_STATUSES:
				return str(enrollment_id), int(installment["installmentNumber"]), token

	raise RuntimeError(
		"No payable installment (Due, Upcoming, or Failed) was found across seeded enrollments."
	)


def verify_idempotent_payment_and_settlement(
	family_headers: dict[str, str],
	admin_headers: dict[str, str],
	settlement_timeout_seconds: int,
) -> None:
	_, baseline_summary = http_json(
		"GET",
		f"{RECONCILIATION_BASE_URL}/api/reconciliation/summary",
		expected_status=200,
		headers=admin_headers,
	)
	baseline_ledger = int(baseline_summary["totalLedgerEntries"])
	baseline_settlements = int(baseline_summary["totalGatewaySettlements"])
	baseline_matched = int(baseline_summary["matchedCount"])

	enrollment_id, installment_number, payment_token = pick_payable_target(family_headers)
	idempotency_key = f"smoke-{uuid.uuid4().hex[:16]}"
	payment_payload = {
		"enrollmentId": enrollment_id,
		"installmentNumber": installment_number,
		"paymentMethodToken": payment_token,
	}
	submit_headers = {**family_headers, IDEMPOTENCY_HEADER: idempotency_key}

	log(
		f"Submitting payment for {enrollment_id} installment #{installment_number} "
		f"with key '{idempotency_key}'"
	)
	_, first_response = http_json(
		"POST",
		f"{BILLING_BASE_URL}/api/payments",
		expected_status=202,
		headers=submit_headers,
		json_body=payment_payload,
	)
	payment_id = first_response["payment"]["id"]
	if not isinstance(payment_id, str) or not payment_id.startswith(PAYMENT_ID_PREFIX):
		raise RuntimeError(f"Unexpected payment ID: {payment_id!r}")
	if first_response.get("replayed") is not False:
		raise RuntimeError("First payment submission unexpectedly returned replayed=true.")

	replay_headers, second_response = http_json(
		"POST",
		f"{BILLING_BASE_URL}/api/payments",
		expected_status=200,
		headers=submit_headers,
		json_body=payment_payload,
	)
	if second_response.get("replayed") is not True:
		raise RuntimeError("Duplicate-click replay did not return replayed=true.")
	if second_response["payment"]["id"] != payment_id:
		raise RuntimeError(
			f"Duplicate-click replay created a second payment ID "
			f"({second_response['payment']['id']} != {payment_id})."
		)
	if replay_headers.get(IDEMPOTENT_REPLAY_HEADER.lower()) != "true":
		raise RuntimeError(
			f"Duplicate-click replay was missing '{IDEMPOTENT_REPLAY_HEADER}: true' header."
		)
	log(f"Idempotency verified: {payment_id} (202 Created -> 200 Replayed)")

	deadline = time.monotonic() + settlement_timeout_seconds
	settled_payment: dict[str, Any] | None = None
	while time.monotonic() < deadline:
		_, current = http_json(
			"GET",
			f"{BILLING_BASE_URL}/api/payments/{urllib.parse.quote(payment_id, safe='')}",
			expected_status=200,
			headers=family_headers,
		)
		if current.get("status") == SETTLED_STATUS and current.get("gatewayTransactionId"):
			settled_payment = current
			break
		time.sleep(POLL_INTERVAL_SECONDS)

	if settled_payment is None:
		raise RuntimeError(
			f"Payment '{payment_id}' did not reach '{SETTLED_STATUS}' within "
			f"{settlement_timeout_seconds}s."
		)
	log(
		f"Async settlement verified: {payment_id} -> Settled "
		f"(gatewayTransactionId={settled_payment['gatewayTransactionId']})"
	)

	reconciled = False
	while time.monotonic() < deadline:
		_, summary = http_json(
			"GET",
			f"{RECONCILIATION_BASE_URL}/api/reconciliation/summary",
			expected_status=200,
			headers=admin_headers,
		)
		if (
			int(summary["totalLedgerEntries"]) >= baseline_ledger + 1
			and int(summary["totalGatewaySettlements"]) >= baseline_settlements + 1
			and int(summary["matchedCount"]) >= baseline_matched + 1
		):
			reconciled = True
			break
		time.sleep(POLL_INTERVAL_SECONDS)

	if not reconciled:
		raise RuntimeError(
			f"Reconciliation.Api did not match ledger + HMAC settlement webhook for '{payment_id}' "
			f"within {settlement_timeout_seconds}s."
		)

	_, sweep = http_json(
		"POST",
		f"{RECONCILIATION_BASE_URL}/api/reconciliation/sweep",
		expected_status=200,
		headers=admin_headers,
		json_body={"gracePeriodSeconds": 0},
	)
	query = urllib.parse.urlencode({"paymentId": payment_id, "status": "Open"})
	_, open_exceptions = http_json(
		"GET",
		f"{RECONCILIATION_BASE_URL}/api/reconciliation/exceptions?{query}",
		expected_status=200,
		headers=admin_headers,
	)
	if open_exceptions:
		raise RuntimeError(
			f"Expected zero open reconciliation exceptions for '{payment_id}', found: {open_exceptions}"
		)
	log(
		f"Reconciliation sweep verified: matchedCount={sweep['summary']['matchedCount']}, "
		f"openExceptionsForPayment=0"
	)


def dump_diagnostics(compose_file: str) -> None:
	log("Smoke test failed — dumping container status and recent logs:")
	run_compose(compose_file, ["ps", "-a"], check=False)
	run_compose(compose_file, ["logs", "--no-color", "--tail", str(FAILURE_LOG_TAIL_LINES)], check=False)


def parse_args() -> argparse.Namespace:
	parser = argparse.ArgumentParser(description="Run end-to-end Docker Compose smoke tests for ScholarPay.")
	parser.add_argument(
		"--compose-file",
		default=DEFAULT_COMPOSE_FILE,
		help=f"Path to Docker Compose file (default: {DEFAULT_COMPOSE_FILE}).",
	)
	parser.add_argument(
		"--use-existing",
		action="store_true",
		help="Run assertions against an already-running local stack without starting or tearing down containers.",
	)
	parser.add_argument(
		"--keep-stack",
		action="store_true",
		help="Leave containers running after the smoke test finishes.",
	)
	parser.add_argument(
		"--wait-timeout",
		type=int,
		default=DEFAULT_WAIT_TIMEOUT_SECONDS,
		help=f"Seconds to wait for all services to report healthy (default: {DEFAULT_WAIT_TIMEOUT_SECONDS}).",
	)
	parser.add_argument(
		"--settlement-timeout",
		type=int,
		default=DEFAULT_SETTLEMENT_TIMEOUT_SECONDS,
		help=f"Seconds to wait for async payment settlement and reconciliation (default: {DEFAULT_SETTLEMENT_TIMEOUT_SECONDS}).",
	)
	return parser.parse_args()


def main() -> int:
	args = parse_args()
	started_stack = False

	try:
		if not args.use_existing:
			run_compose(args.compose_file, ["down", "-v", "--remove-orphans"], check=False)
			run_compose(
				args.compose_file,
				["up", "-d", "--build", "--wait", "--wait-timeout", str(args.wait_timeout)],
			)
			started_stack = True

		verify_health_endpoints()
		family_headers = {"Authorization": f"Bearer {fetch_demo_token(FAMILY_ROLE)}"}
		admin_headers = {"Authorization": f"Bearer {fetch_demo_token(ADMIN_ROLE)}"}
		verify_idempotent_payment_and_settlement(
			family_headers,
			admin_headers,
			args.settlement_timeout,
		)
		log("ALL SMOKE CHECKS PASSED.")
		return 0
	except Exception as exc:
		print(f"[compose-smoke] ERROR: {exc}", file=sys.stderr, flush=True)
		dump_diagnostics(args.compose_file)
		return 1
	finally:
		if started_stack and not args.keep_stack:
			run_compose(args.compose_file, ["down", "-v", "--remove-orphans"], check=False)


if __name__ == "__main__":
	sys.exit(main())
