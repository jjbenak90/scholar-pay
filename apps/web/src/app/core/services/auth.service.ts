import { HttpClient } from '@angular/common/http';
import { Injectable, computed, inject, signal } from '@angular/core';
import {
	type Observable,
	catchError,
	finalize,
	of,
	tap,
	throwError,
} from 'rxjs';
import { API_BASE_URLS } from '../constants/domain.constants';
import type {
	DemoTokenRequest,
	DemoTokenResponse,
	UserRole,
} from '../models/domain.models';

export type AuthSession = DemoTokenResponse;

export const AUTH_SESSION_STORAGE_KEY = 'scholarpay.auth.session' as const;
const DEMO_TOKEN_PATH = '/api/auth/demo-token' as const;

function isValidUserRole(value: unknown): value is UserRole {
	return value === 'Family' || value === 'Admin';
}

function isValidAuthSession(value: unknown): value is AuthSession {
	if (typeof value !== 'object' || value === null) {
		return false;
	}

	const candidate = value as Record<string, unknown>;
	return (
		typeof candidate['token'] === 'string' &&
		candidate['token'].trim().length > 0 &&
		isValidUserRole(candidate['role']) &&
		typeof candidate['userId'] === 'string' &&
		typeof candidate['displayName'] === 'string' &&
		typeof candidate['email'] === 'string'
	);
}

function readStoredSession(): AuthSession | null {
	try {
		const raw = globalThis.sessionStorage?.getItem(
			AUTH_SESSION_STORAGE_KEY
		);
		if (!raw) {
			return null;
		}

		const parsed: unknown = JSON.parse(raw);
		if (!isValidAuthSession(parsed)) {
			globalThis.sessionStorage?.removeItem(AUTH_SESSION_STORAGE_KEY);
			return null;
		}

		return parsed;
	} catch {
		return null;
	}
}

function writeStoredSession(session: AuthSession | null): void {
	try {
		if (session === null) {
			globalThis.sessionStorage?.removeItem(AUTH_SESSION_STORAGE_KEY);
			return;
		}

		globalThis.sessionStorage?.setItem(
			AUTH_SESSION_STORAGE_KEY,
			JSON.stringify(session)
		);
	} catch {
		// Ignore restricted storage environments (e.g., private browsing).
	}
}

@Injectable({ providedIn: 'root' })
export class AuthService {
	private readonly http = inject(HttpClient);
	private readonly _session = signal<AuthSession | null>(readStoredSession());
	private readonly _isLoading = signal(false);
	private readonly _errorMessage = signal<string | null>(null);

	readonly session = this._session.asReadonly();
	readonly isLoading = this._isLoading.asReadonly();
	readonly errorMessage = this._errorMessage.asReadonly();

	readonly isAuthenticated = computed(() => this._session() !== null);
	readonly role = computed<UserRole | null>(
		() => this._session()?.role ?? null
	);
	readonly isAdmin = computed(() => this._session()?.role === 'Admin');
	readonly isFamily = computed(() => this._session()?.role === 'Family');
	readonly token = computed(() => this._session()?.token ?? null);

	switchPersona(role: UserRole): Observable<DemoTokenResponse> {
		const body: DemoTokenRequest = { role };
		this._isLoading.set(true);
		this._errorMessage.set(null);

		return this.http
			.post<DemoTokenResponse>(
				`${API_BASE_URLS.BILLING}${DEMO_TOKEN_PATH}`,
				body
			)
			.pipe(
				tap((response) => {
					this._session.set(response);
					writeStoredSession(response);
				}),
				catchError((error: unknown) => {
					this._errorMessage.set(
						`Unable to switch to ${role} persona. Ensure Billing API is running.`
					);
					return throwError(() => error);
				}),
				finalize(() => {
					this._isLoading.set(false);
				})
			);
	}

	ensureAuthenticated(
		defaultRole: UserRole = 'Family'
	): Observable<DemoTokenResponse> {
		const current = this._session();
		if (current !== null) {
			return of(current);
		}

		return this.switchPersona(defaultRole);
	}

	clearSession(): void {
		this._session.set(null);
		this._errorMessage.set(null);
		writeStoredSession(null);
	}
}
