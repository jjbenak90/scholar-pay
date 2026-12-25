import type { HttpInterceptorFn } from '@angular/common/http';
import { IDEMPOTENCY_HEADER } from '../constants/domain.constants';

const IDEMPOTENCY_KEY_PREFIX = 'pay-' as const;
const RANDOM_SLICE_START = 2;
const RANDOM_SLICE_LENGTH = 12;
const BASE36_RADIX = 36;
const PAYMENTS_SUBMIT_PATH_PATTERN = /\/api\/payments(?:\?.*)?$/i;

export function generateIdempotencyKey(): string {
	const randomUuid = globalThis.crypto?.randomUUID?.();
	if (randomUuid) {
		return `${IDEMPOTENCY_KEY_PREFIX}${randomUuid}`;
	}

	const entropy = Math.random()
		.toString(BASE36_RADIX)
		.slice(RANDOM_SLICE_START, RANDOM_SLICE_START + RANDOM_SLICE_LENGTH);
	return `${IDEMPOTENCY_KEY_PREFIX}${Date.now()}-${entropy}`;
}

export function requiresIdempotencyKey(method: string, url: string): boolean {
	if (method.toUpperCase() !== 'POST') {
		return false;
	}

	return PAYMENTS_SUBMIT_PATH_PATTERN.test(url);
}

export const idempotencyInterceptor: HttpInterceptorFn = (req, next) => {
	if (
		!requiresIdempotencyKey(req.method, req.url) ||
		req.headers.has(IDEMPOTENCY_HEADER)
	) {
		return next(req);
	}

	const requestWithKey = req.clone({
		setHeaders: {
			[IDEMPOTENCY_HEADER]: generateIdempotencyKey(),
		},
	});

	return next(requestWithKey);
};
