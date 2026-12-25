import { HttpClient, HttpHeaders, HttpParams } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import type { Observable } from 'rxjs';
import {
	API_BASE_URLS,
	IDEMPOTENCY_HEADER,
} from '../constants/domain.constants';
import type {
	AutopayBatchResult,
	CreatePaymentMethodRequest,
	CreatePlanTemplateRequest,
	Institution,
	PaymentPlanTemplate,
	PaymentRecord,
	StudentEnrollment,
	SubmitPaymentRequest,
	SubmitPaymentResponse,
	TokenizedPaymentMethod,
	UpdateAutopayRequest,
} from '../models/domain.models';

@Injectable({ providedIn: 'root' })
export class BillingApiService {
	private readonly http = inject(HttpClient);
	private readonly baseUrl = API_BASE_URLS.BILLING;

	getInstitutions(): Observable<readonly Institution[]> {
		return this.http.get<readonly Institution[]>(
			`${this.baseUrl}/api/institutions`
		);
	}

	getPlans(
		institutionId?: string
	): Observable<readonly PaymentPlanTemplate[]> {
		const trimmed = institutionId?.trim();
		const params = trimmed
			? new HttpParams().set('institutionId', trimmed)
			: undefined;

		return this.http.get<readonly PaymentPlanTemplate[]>(
			`${this.baseUrl}/api/plans`,
			{ params }
		);
	}

	createPlan(
		request: CreatePlanTemplateRequest
	): Observable<PaymentPlanTemplate> {
		return this.http.post<PaymentPlanTemplate>(
			`${this.baseUrl}/api/plans`,
			request
		);
	}

	getEnrollments(): Observable<readonly StudentEnrollment[]> {
		return this.http.get<readonly StudentEnrollment[]>(
			`${this.baseUrl}/api/enrollments`
		);
	}

	updateAutopay(
		enrollmentId: string,
		request: UpdateAutopayRequest
	): Observable<StudentEnrollment> {
		const encodedId = encodeURIComponent(enrollmentId.trim());
		return this.http.patch<StudentEnrollment>(
			`${this.baseUrl}/api/enrollments/${encodedId}/autopay`,
			request
		);
	}

	getPaymentMethods(): Observable<readonly TokenizedPaymentMethod[]> {
		return this.http.get<readonly TokenizedPaymentMethod[]>(
			`${this.baseUrl}/api/payment-methods`
		);
	}

	createPaymentMethod(
		request: CreatePaymentMethodRequest
	): Observable<TokenizedPaymentMethod> {
		return this.http.post<TokenizedPaymentMethod>(
			`${this.baseUrl}/api/payment-methods`,
			request
		);
	}

	getPayments(enrollmentId?: string): Observable<readonly PaymentRecord[]> {
		const trimmed = enrollmentId?.trim();
		const params = trimmed
			? new HttpParams().set('enrollmentId', trimmed)
			: undefined;

		return this.http.get<readonly PaymentRecord[]>(
			`${this.baseUrl}/api/payments`,
			{ params }
		);
	}

	getPaymentById(paymentId: string): Observable<PaymentRecord> {
		const encodedId = encodeURIComponent(paymentId.trim());
		return this.http.get<PaymentRecord>(
			`${this.baseUrl}/api/payments/${encodedId}`
		);
	}

	submitPayment(
		request: SubmitPaymentRequest,
		idempotencyKey?: string
	): Observable<SubmitPaymentResponse> {
		const trimmedKey = idempotencyKey?.trim();
		const headers = trimmedKey
			? new HttpHeaders({ [IDEMPOTENCY_HEADER]: trimmedKey })
			: undefined;

		return this.http.post<SubmitPaymentResponse>(
			`${this.baseUrl}/api/payments`,
			request,
			{ headers }
		);
	}

	runAutopayBatch(): Observable<AutopayBatchResult> {
		return this.http.post<AutopayBatchResult>(
			`${this.baseUrl}/api/autopay/run`,
			{}
		);
	}
}
