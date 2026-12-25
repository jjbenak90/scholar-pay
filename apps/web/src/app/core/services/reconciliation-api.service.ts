import { HttpClient, HttpParams } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import type { Observable } from 'rxjs';
import { API_BASE_URLS } from '../constants/domain.constants';
import type {
	AuditEntry,
	ChaosSettings,
	ReconciliationExceptionRecord,
	ReconciliationExceptionStatus,
	ReconciliationExceptionType,
	ReconciliationSummary,
	ReconciliationSweepRequest,
	ReconciliationSweepResponse,
	TriageActionRequest,
} from '../models/domain.models';

export interface ReconciliationExceptionFilters {
	readonly status?: ReconciliationExceptionStatus | '';
	readonly exceptionType?: ReconciliationExceptionType | '';
	readonly paymentId?: string;
}

@Injectable({ providedIn: 'root' })
export class ReconciliationApiService {
	private readonly http = inject(HttpClient);
	private readonly baseUrl = API_BASE_URLS.RECONCILIATION;

	getSummary(): Observable<ReconciliationSummary> {
		return this.http.get<ReconciliationSummary>(
			`${this.baseUrl}/api/reconciliation/summary`
		);
	}

	getExceptions(
		filters?: ReconciliationExceptionFilters
	): Observable<readonly ReconciliationExceptionRecord[]> {
		let params = new HttpParams();

		if (filters?.status?.trim()) {
			params = params.set('status', filters.status.trim());
		}

		if (filters?.exceptionType?.trim()) {
			params = params.set('exceptionType', filters.exceptionType.trim());
		}

		if (filters?.paymentId?.trim()) {
			params = params.set('paymentId', filters.paymentId.trim());
		}

		return this.http.get<readonly ReconciliationExceptionRecord[]>(
			`${this.baseUrl}/api/reconciliation/exceptions`,
			{ params }
		);
	}

	getExceptionById(
		exceptionId: string
	): Observable<ReconciliationExceptionRecord> {
		const encodedId = encodeURIComponent(exceptionId.trim());
		return this.http.get<ReconciliationExceptionRecord>(
			`${this.baseUrl}/api/reconciliation/exceptions/${encodedId}`
		);
	}

	runSweep(
		request: ReconciliationSweepRequest = {}
	): Observable<ReconciliationSweepResponse> {
		return this.http.post<ReconciliationSweepResponse>(
			`${this.baseUrl}/api/reconciliation/sweep`,
			request
		);
	}

	resolveException(
		exceptionId: string,
		request: TriageActionRequest
	): Observable<ReconciliationExceptionRecord> {
		const encodedId = encodeURIComponent(exceptionId.trim());
		return this.http.post<ReconciliationExceptionRecord>(
			`${this.baseUrl}/api/reconciliation/exceptions/${encodedId}/resolve`,
			request
		);
	}

	dismissException(
		exceptionId: string,
		request: TriageActionRequest
	): Observable<ReconciliationExceptionRecord> {
		const encodedId = encodeURIComponent(exceptionId.trim());
		return this.http.post<ReconciliationExceptionRecord>(
			`${this.baseUrl}/api/reconciliation/exceptions/${encodedId}/dismiss`,
			request
		);
	}

	replayException(
		exceptionId: string,
		request: TriageActionRequest
	): Observable<ReconciliationExceptionRecord> {
		const encodedId = encodeURIComponent(exceptionId.trim());
		return this.http.post<ReconciliationExceptionRecord>(
			`${this.baseUrl}/api/reconciliation/exceptions/${encodedId}/replay`,
			request
		);
	}

	getAuditEntries(
		paymentId?: string,
		limit?: number
	): Observable<readonly AuditEntry[]> {
		let params = new HttpParams();

		if (paymentId?.trim()) {
			params = params.set('paymentId', paymentId.trim());
		}

		if (limit !== undefined) {
			params = params.set('limit', String(limit));
		}

		return this.http.get<readonly AuditEntry[]>(
			`${this.baseUrl}/api/audit`,
			{
				params,
			}
		);
	}

	getChaosSettings(): Observable<ChaosSettings> {
		return this.http.get<ChaosSettings>(`${this.baseUrl}/api/admin/chaos`);
	}

	updateChaosSettings(settings: ChaosSettings): Observable<ChaosSettings> {
		return this.http.put<ChaosSettings>(
			`${this.baseUrl}/api/admin/chaos`,
			settings
		);
	}

	resetChaosSettings(): Observable<ChaosSettings> {
		return this.http.post<ChaosSettings>(
			`${this.baseUrl}/api/admin/chaos/reset`,
			{}
		);
	}
}
