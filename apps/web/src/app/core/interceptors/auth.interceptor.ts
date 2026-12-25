import type { HttpInterceptorFn } from '@angular/common/http';
import { inject } from '@angular/core';
import { API_BASE_URLS } from '../constants/domain.constants';
import { AuthService } from '../services/auth.service';

const AUTHORIZATION_HEADER = 'Authorization' as const;
const DEMO_TOKEN_SEGMENT = '/api/auth/demo-token' as const;

export function isTrustedApiUrl(url: string): boolean {
	if (url.startsWith('/api/')) {
		return true;
	}

	return (
		url.startsWith(API_BASE_URLS.BILLING) ||
		url.startsWith(API_BASE_URLS.RECONCILIATION)
	);
}

export const authInterceptor: HttpInterceptorFn = (req, next) => {
	const token = inject(AuthService).token();

	if (
		!token ||
		req.headers.has(AUTHORIZATION_HEADER) ||
		req.url.includes(DEMO_TOKEN_SEGMENT) ||
		!isTrustedApiUrl(req.url)
	) {
		return next(req);
	}

	const authenticatedRequest = req.clone({
		setHeaders: {
			[AUTHORIZATION_HEADER]: `Bearer ${token}`,
		},
	});

	return next(authenticatedRequest);
};
