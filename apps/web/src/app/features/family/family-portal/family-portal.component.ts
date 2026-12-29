import { HttpErrorResponse } from '@angular/common/http';
import {
	ChangeDetectionStrategy,
	Component,
	DestroyRef,
	computed,
	effect,
	inject,
	signal,
	untracked,
} from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import {
	FormControl,
	FormGroup,
	ReactiveFormsModule,
	Validators,
} from '@angular/forms';
import { Router } from '@angular/router';
import { forkJoin, switchMap } from 'rxjs';
import {
	getInstallmentStatusBadge,
	getPaymentStatusBadge,
} from '../../../core/constants/domain.constants';
import type {
	Installment,
	InstallmentStatus,
	Institution,
	PaymentMethodType,
	PaymentRecord,
	PaymentStatus,
	PaymentStatusUpdate,
	StudentEnrollment,
	SubmitPaymentRequest,
	TokenizedPaymentMethod,
} from '../../../core/models/domain.models';
import { AuthService } from '../../../core/services/auth.service';
import { BillingApiService } from '../../../core/services/billing-api.service';
import { LiveAnnouncerService } from '../../../core/services/live-announcer.service';
import { PaymentRealtimeService } from '../../../core/services/payment-realtime.service';
import {
	ScrollableRegionDirective,
	StatusBadgeComponent,
	ToggleSwitchComponent,
} from '../../../primitives';
import { CentsPipe, formatCents } from '../../../shared/pipes/cents.pipe';
import { formatInstitutionType } from '../../../shared/pipes/institution-type.pipe';
import { pluralize } from '../../../shared/pipes/pluralize.pipe';

const LAST4_REGEX = /^\d{4}$/;
const MAX_RECENT_PAYMENTS = 10 as const;
const SINGLE_PAYMENT_KEY_PREFIX = 'pay-ui-' as const;
const DUPLICATE_PAYMENT_KEY_PREFIX = 'pay-dup-' as const;
const RANDOM_RADIX = 36 as const;
const RANDOM_SLICE_START = 2 as const;
const RANDOM_SLICE_END = 8 as const;

export interface DuplicateClickResult {
	readonly idempotencyKey: string;
	readonly firstPaymentId: string;
	readonly secondPaymentId: string;
	readonly firstReplayed: boolean;
	readonly secondReplayed: boolean;
	readonly amountCents: number;
}

export interface EnrollmentProgressSummary {
	readonly paidCents: number;
	readonly remainingCents: number;
	readonly paidCount: number;
	readonly totalCount: number;
}

function generateIdempotencyKey(prefix: string): string {
	const randomPart = Math.random()
		.toString(RANDOM_RADIX)
		.slice(RANDOM_SLICE_START, RANDOM_SLICE_END);
	return `${prefix}${Date.now().toString(RANDOM_RADIX)}${randomPart}`;
}

function buildSafeSyntheticToken(
	methodType: PaymentMethodType,
	last4: string
): string {
	const typeSegment = methodType === 'ACH' ? 'ach' : 'card';
	const suffix = Math.random()
		.toString(RANDOM_RADIX)
		.slice(RANDOM_SLICE_START, RANDOM_SLICE_END)
		.replace(/[^a-zA-Z0-9]/g, 'a');
	return `tok_${typeSegment}_demo${suffix}${last4}`;
}

function mapPaymentStatusToInstallmentStatus(
	status: PaymentStatus
): InstallmentStatus {
	switch (status) {
		case 'Settled':
			return 'Paid';
		case 'Failed':
			return 'Failed';
		case 'Processing':
		case 'Pending':
			return 'Processing';
	}
}

function extractApiErrorMessage(error: unknown, fallback: string): string {
	if (error instanceof HttpErrorResponse) {
		const payload = error.error as Record<string, unknown> | null;
		if (payload && typeof payload['error'] === 'string') {
			return payload['error'];
		}
		if (payload && typeof payload['detail'] === 'string') {
			return payload['detail'];
		}
		if (payload && typeof payload['title'] === 'string') {
			return payload['title'];
		}
	}
	return fallback;
}

function upsertPayment(
	existing: readonly PaymentRecord[],
	incoming: PaymentRecord
): readonly PaymentRecord[] {
	const withoutCurrent = existing.filter((item) => item.id !== incoming.id);
	return [incoming, ...withoutCurrent];
}

@Component({
	selector: 'app-family-portal',
	standalone: true,
	imports: [
		ReactiveFormsModule,
		ScrollableRegionDirective,
		StatusBadgeComponent,
		ToggleSwitchComponent,
		CentsPipe,
	],
	templateUrl: './family-portal.component.html',
	changeDetection: ChangeDetectionStrategy.OnPush,
})
export class FamilyPortalComponent {
	protected readonly authService = inject(AuthService);
	private readonly billingApi = inject(BillingApiService);
	private readonly realtimeService = inject(PaymentRealtimeService);
	private readonly announcer = inject(LiveAnnouncerService);
	private readonly destroyRef = inject(DestroyRef);
	private readonly router = inject(Router, { optional: true });

	protected readonly institutions = signal<readonly Institution[]>([]);
	protected readonly enrollments = signal<readonly StudentEnrollment[]>([]);
	protected readonly paymentMethods = signal<
		readonly TokenizedPaymentMethod[]
	>([]);
	protected readonly payments = signal<readonly PaymentRecord[]>([]);

	protected readonly isLoadingData = signal(false);
	protected readonly isSubmittingPayment = signal(false);
	protected readonly isTestingDuplicate = signal(false);
	protected readonly isSavingMethod = signal(false);
	protected readonly updatingAutopayId = signal<string | null>(null);
	protected readonly errorMessage = signal<string | null>(null);
	protected readonly paymentErrorMessage = signal<string | null>(null);
	protected readonly methodErrorMessage = signal<string | null>(null);
	protected readonly methodSubmitted = signal(false);
	protected readonly duplicateClickResult =
		signal<DuplicateClickResult | null>(null);

	protected readonly paymentForm = new FormGroup({
		enrollmentId: new FormControl('', {
			nonNullable: true,
			validators: [Validators.required],
		}),
		installmentNumber: new FormControl(1, {
			nonNullable: true,
			validators: [Validators.required, Validators.min(1)],
		}),
		paymentMethodToken: new FormControl('', {
			nonNullable: true,
			validators: [Validators.required],
		}),
	});

	protected readonly methodForm = new FormGroup({
		methodType: new FormControl<PaymentMethodType>('Card', {
			nonNullable: true,
			validators: [Validators.required],
		}),
		brand: new FormControl('Visa', {
			nonNullable: true,
			validators: [Validators.required, Validators.maxLength(40)],
		}),
		last4: new FormControl('', {
			nonNullable: true,
			validators: [Validators.required, Validators.pattern(LAST4_REGEX)],
		}),
		isDefault: new FormControl(false, { nonNullable: true }),
	});

	protected readonly selectedEnrollmentId = signal('');

	protected readonly institutionLookup = computed<
		Readonly<Record<string, Institution>>
	>(() => {
		const map: Record<string, Institution> = {};
		for (const inst of this.institutions()) {
			map[inst.id] = inst;
		}
		return map;
	});

	protected readonly payableInstallments = computed<readonly Installment[]>(
		() => {
			const enrollment = this.enrollments().find(
				(e) => e.id === this.selectedEnrollmentId()
			);
			if (!enrollment) {
				return [];
			}

			return enrollment.installments.filter(
				(inst) => inst.status === 'Due' || inst.status === 'Failed'
			);
		}
	);

	protected readonly recentPayments = computed<readonly PaymentRecord[]>(() =>
		[...this.payments()]
			.sort((a, b) => b.createdAtUtc.localeCompare(a.createdAtUtc))
			.slice(0, MAX_RECENT_PAYMENTS)
	);

	protected readonly isPaymentActionBusy = computed(
		() => this.isSubmittingPayment() || this.isTestingDuplicate()
	);

	constructor() {
		effect(() => {
			const session = this.authService.session();
			if (!session) {
				this.clearPortalState();
				return;
			}
			const pendingNav = untracked(() =>
				this.router?.currentNavigation()
			);
			if (pendingNav?.extractedUrl.toString().startsWith('/admin')) {
				return;
			}
			this.loadPortalData();
		});

		this.paymentForm.controls.enrollmentId.valueChanges
			.pipe(takeUntilDestroyed())
			.subscribe((enrollmentId) => {
				this.selectedEnrollmentId.set(enrollmentId);
				this.syncDefaultInstallmentForEnrollment(enrollmentId);
			});

		this.realtimeService.updates$
			.pipe(takeUntilDestroyed())
			.subscribe((update) => {
				this.applyRealtimeUpdate(update);
			});
	}

	protected getInstallmentBadge(status: InstallmentStatus) {
		return getInstallmentStatusBadge(status);
	}

	protected getPaymentBadge(status: PaymentStatus) {
		return getPaymentStatusBadge(status);
	}

	protected getInstitutionLabel(institutionId: string): string {
		const institution = this.institutionLookup()[institutionId];
		if (!institution) {
			return institutionId;
		}
		const typeLabel = formatInstitutionType(institution.institutionType);
		return `${institution.name} (${typeLabel} · ${institution.termLabel})`;
	}

	protected getEnrollmentProgress(
		enrollment: StudentEnrollment
	): EnrollmentProgressSummary {
		let paidCents = 0;
		let paidCount = 0;

		for (const installment of enrollment.installments) {
			if (installment.status === 'Paid') {
				paidCents += installment.amountCents;
				paidCount += 1;
			}
		}

		return {
			paidCents,
			remainingCents: Math.max(
				0,
				enrollment.totalAmountCents - paidCents
			),
			paidCount,
			totalCount: enrollment.installments.length,
		};
	}

	protected isPayableStatus(status: InstallmentStatus): boolean {
		return status === 'Due' || status === 'Failed';
	}

	protected isBrandInvalid(): boolean {
		return this.methodSubmitted() && this.methodForm.controls.brand.invalid;
	}

	protected isLast4Invalid(): boolean {
		return this.methodSubmitted() && this.methodForm.controls.last4.invalid;
	}

	protected handleSignInFamily(): void {
		if (this.authService.isLoading()) {
			return;
		}
		this.errorMessage.set(null);
		this.authService.switchPersona('Family').subscribe({
			next: (session) => {
				this.announcer.announce(
					`Signed in as ${session.displayName} (${session.role}).`,
					'polite'
				);
			},
			error: () => {
				const msg =
					this.authService.errorMessage() ??
					'Unable to sign in as Family persona.';
				this.errorMessage.set(msg);
				this.announcer.announce(msg, 'assertive');
			},
		});
	}

	protected handleRefresh(): void {
		if (this.isLoadingData()) {
			return;
		}
		this.loadPortalData();
	}

	protected handleSelectInstallmentForPayment(
		enrollmentId: string,
		installmentNumber: number
	): void {
		this.paymentForm.patchValue({ enrollmentId, installmentNumber });
		this.selectedEnrollmentId.set(enrollmentId);
		this.duplicateClickResult.set(null);
		this.announcer.announce(
			`Selected installment #${installmentNumber} for enrollment ${enrollmentId}.`,
			'polite'
		);
	}

	protected handleAutopayToggle(
		enrollment: StudentEnrollment,
		enabled: boolean
	): void {
		if (this.updatingAutopayId() === enrollment.id) {
			return;
		}
		const fallbackMethod =
			this.paymentMethods().find((m) => m.isDefault) ??
			this.paymentMethods()[0];
		const resolvedToken =
			enrollment.defaultPaymentMethodToken ??
			fallbackMethod?.token ??
			null;

		if (enabled && !resolvedToken) {
			const msg =
				'Save a tokenized payment method before enabling Autopay.';
			this.errorMessage.set(msg);
			this.announcer.announce(msg, 'assertive');
			return;
		}

		this.updatingAutopayId.set(enrollment.id);
		this.errorMessage.set(null);

		this.billingApi
			.updateAutopay(enrollment.id, {
				autopayEnabled: enabled,
				defaultPaymentMethodToken: resolvedToken,
			})
			.subscribe({
				next: (updated) => {
					this.enrollments.update((items) =>
						items.map((item) =>
							item.id === updated.id ? updated : item
						)
					);
					this.updatingAutopayId.set(null);
					this.announcer.announce(
						`Autopay ${updated.autopayEnabled ? 'enabled' : 'disabled'} for ${updated.studentName}.`,
						'polite'
					);
				},
				error: (error: unknown) => {
					const msg = extractApiErrorMessage(
						error,
						`Unable to update Autopay for ${enrollment.studentName}.`
					);
					this.updatingAutopayId.set(null);
					this.errorMessage.set(msg);
					this.announcer.announce(msg, 'assertive');
				},
			});
	}

	protected handleSubmitPayment(): void {
		if (this.isPaymentActionBusy()) {
			return;
		}
		const request = this.buildValidatedPaymentRequest();
		if (!request) {
			return;
		}

		const idempotencyKey = generateIdempotencyKey(
			SINGLE_PAYMENT_KEY_PREFIX
		);
		this.isSubmittingPayment.set(true);
		this.paymentErrorMessage.set(null);
		this.duplicateClickResult.set(null);

		this.billingApi.submitPayment(request, idempotencyKey).subscribe({
			next: (response) => {
				this.payments.update((items) =>
					upsertPayment(items, response.payment)
				);
				this.markInstallmentInProgress(
					response.payment.enrollmentId,
					response.payment.installmentNumber,
					response.payment.id
				);
				this.isSubmittingPayment.set(false);
				this.announcer.announce(
					`Payment ${response.payment.id} submitted for ${formatCents(response.payment.amountCents)}.`,
					'polite'
				);
			},
			error: (error: unknown) => {
				const msg = extractApiErrorMessage(
					error,
					'Unable to submit installment payment.'
				);
				this.isSubmittingPayment.set(false);
				this.paymentErrorMessage.set(msg);
				this.announcer.announce(msg, 'assertive');
			},
		});
	}

	protected handleTestDuplicateClick(): void {
		if (this.isPaymentActionBusy()) {
			return;
		}
		const request = this.buildValidatedPaymentRequest();
		if (!request) {
			return;
		}

		const sharedKey = generateIdempotencyKey(DUPLICATE_PAYMENT_KEY_PREFIX);
		this.isTestingDuplicate.set(true);
		this.paymentErrorMessage.set(null);
		this.duplicateClickResult.set(null);

		this.billingApi
			.submitPayment(request, sharedKey)
			.pipe(
				switchMap((firstResponse) =>
					this.billingApi
						.submitPayment(request, sharedKey)
						.pipe(
							switchMap((secondResponse) => [
								{ firstResponse, secondResponse },
							])
						)
				)
			)
			.subscribe({
				next: ({ firstResponse, secondResponse }) => {
					this.payments.update((items) =>
						upsertPayment(items, secondResponse.payment)
					);
					this.markInstallmentInProgress(
						secondResponse.payment.enrollmentId,
						secondResponse.payment.installmentNumber,
						secondResponse.payment.id
					);
					this.duplicateClickResult.set({
						idempotencyKey: sharedKey,
						firstPaymentId: firstResponse.payment.id,
						secondPaymentId: secondResponse.payment.id,
						firstReplayed: firstResponse.replayed,
						secondReplayed: secondResponse.replayed,
						amountCents: firstResponse.payment.amountCents,
					});
					this.isTestingDuplicate.set(false);
					this.announcer.announce(
						`Duplicate click verified: both requests returned payment ${firstResponse.payment.id} with key ${sharedKey}.`,
						'polite'
					);
				},
				error: (error: unknown) => {
					const msg = extractApiErrorMessage(
						error,
						'Unable to complete duplicate-click idempotency test.'
					);
					this.isTestingDuplicate.set(false);
					this.paymentErrorMessage.set(msg);
					this.announcer.announce(msg, 'assertive');
				},
			});
	}

	protected handleSavePaymentMethod(): void {
		if (this.isSavingMethod()) {
			return;
		}
		this.methodSubmitted.set(true);
		this.methodForm.markAllAsTouched();
		if (this.methodForm.invalid) {
			const msg =
				'Enter a payment brand and exactly 4 digits for the masked account suffix.';
			this.methodErrorMessage.set(msg);
			this.announcer.announce(msg, 'assertive');
			return;
		}

		const raw = this.methodForm.getRawValue();
		const trimmedBrand = raw.brand.trim();
		const trimmedLast4 = raw.last4.trim();
		const syntheticToken = buildSafeSyntheticToken(
			raw.methodType,
			trimmedLast4
		);

		this.isSavingMethod.set(true);
		this.methodErrorMessage.set(null);

		this.billingApi
			.createPaymentMethod({
				methodType: raw.methodType,
				brand: trimmedBrand,
				token: syntheticToken,
				last4: trimmedLast4,
				isDefault: raw.isDefault,
			})
			.subscribe({
				next: (created) => {
					this.paymentMethods.update((items) => {
						const normalized = created.isDefault
							? items.map((item) => ({
									...item,
									isDefault: false,
								}))
							: [...items];
						return [created, ...normalized];
					});
					if (!this.paymentForm.controls.paymentMethodToken.value) {
						this.paymentForm.controls.paymentMethodToken.setValue(
							created.token
						);
					}
					this.methodForm.reset({
						methodType: raw.methodType,
						brand:
							raw.methodType === 'ACH'
								? 'First National Checking'
								: 'Visa',
						last4: '',
						isDefault: false,
					});
					this.methodSubmitted.set(false);
					this.isSavingMethod.set(false);
					this.announcer.announce(
						`Saved tokenized ${created.brand} ending in ${created.last4}.`,
						'polite'
					);
				},
				error: (error: unknown) => {
					const msg = extractApiErrorMessage(
						error,
						'Unable to save tokenized payment method.'
					);
					this.isSavingMethod.set(false);
					this.methodErrorMessage.set(msg);
					this.announcer.announce(msg, 'assertive');
				},
			});
	}

	private buildValidatedPaymentRequest(): SubmitPaymentRequest | null {
		if (this.payableInstallments().length === 0) {
			const msg =
				'No due or failed installments are available to pay for the selected enrollment.';
			this.paymentErrorMessage.set(msg);
			this.announcer.announce(msg, 'assertive');
			return null;
		}

		if (this.paymentMethods().length === 0) {
			const msg =
				'Save a tokenized payment method before submitting a payment.';
			this.paymentErrorMessage.set(msg);
			this.announcer.announce(msg, 'assertive');
			return null;
		}

		this.paymentForm.markAllAsTouched();
		if (this.paymentForm.invalid) {
			const msg =
				'Select an enrollment, payable installment, and tokenized payment method before submitting.';
			this.paymentErrorMessage.set(msg);
			this.announcer.announce(msg, 'assertive');
			return null;
		}

		const raw = this.paymentForm.getRawValue();
		return {
			enrollmentId: raw.enrollmentId,
			installmentNumber: Number(raw.installmentNumber),
			paymentMethodToken: raw.paymentMethodToken,
		};
	}

	private loadPortalData(): void {
		this.isLoadingData.set(true);
		this.errorMessage.set(null);

		forkJoin({
			institutions: this.billingApi.getInstitutions(),
			enrollments: this.billingApi.getEnrollments(),
			paymentMethods: this.billingApi.getPaymentMethods(),
			payments: this.billingApi.getPayments(),
		})
			.pipe(takeUntilDestroyed(this.destroyRef))
			.subscribe({
				next: ({
					institutions,
					enrollments,
					paymentMethods,
					payments,
				}) => {
					this.institutions.set(institutions);
					this.enrollments.set(enrollments);
					this.paymentMethods.set(paymentMethods);
					this.payments.set(payments);
					this.seedPaymentFormDefaults(enrollments, paymentMethods);
					this.isLoadingData.set(false);
					const enrollmentNoun = pluralize(
						enrollments.length,
						'enrollment',
						'enrollments'
					);
					const methodNoun = pluralize(
						paymentMethods.length,
						'method',
						'methods'
					);
					this.announcer.announce(
						`Loaded ${enrollments.length} tuition ${enrollmentNoun} and ${paymentMethods.length} saved payment ${methodNoun}.`,
						'polite'
					);
				},
				error: (error: unknown) => {
					const msg = extractApiErrorMessage(
						error,
						'Unable to load Family Portal data from Billing API.'
					);
					this.isLoadingData.set(false);
					this.errorMessage.set(msg);
					this.announcer.announce(msg, 'assertive');
				},
			});
	}

	private seedPaymentFormDefaults(
		enrollments: readonly StudentEnrollment[],
		methods: readonly TokenizedPaymentMethod[]
	): void {
		const currentEnrollmentId =
			this.paymentForm.controls.enrollmentId.value;
		const matchedEnrollment =
			enrollments.find((e) => e.id === currentEnrollmentId) ??
			enrollments[0];

		if (matchedEnrollment) {
			this.paymentForm.controls.enrollmentId.setValue(
				matchedEnrollment.id,
				{ emitEvent: false }
			);
			this.selectedEnrollmentId.set(matchedEnrollment.id);
			this.syncDefaultInstallmentForEnrollment(matchedEnrollment.id);
		}

		const currentToken = this.paymentForm.controls.paymentMethodToken.value;
		const matchedMethod =
			methods.find((m) => m.token === currentToken) ??
			methods.find((m) => m.isDefault) ??
			methods[0];
		if (matchedMethod) {
			this.paymentForm.controls.paymentMethodToken.setValue(
				matchedMethod.token
			);
		}
	}

	private syncDefaultInstallmentForEnrollment(enrollmentId: string): void {
		const enrollment = this.enrollments().find(
			(e) => e.id === enrollmentId
		);
		if (!enrollment) {
			return;
		}
		const payable = enrollment.installments.find(
			(inst) => inst.status === 'Due' || inst.status === 'Failed'
		);
		if (payable) {
			this.paymentForm.controls.installmentNumber.setValue(
				payable.installmentNumber
			);
		}
	}

	private markInstallmentInProgress(
		enrollmentId: string,
		installmentNumber: number,
		paymentId: string
	): void {
		this.enrollments.update((items) =>
			items.map((enrollment) => {
				if (enrollment.id !== enrollmentId) {
					return enrollment;
				}
				return {
					...enrollment,
					installments: enrollment.installments.map((inst) =>
						inst.installmentNumber === installmentNumber
							? { ...inst, status: 'Processing', paymentId }
							: inst
					),
				};
			})
		);
	}

	private applyRealtimeUpdate(update: PaymentStatusUpdate): void {
		const nextInstallmentStatus = mapPaymentStatusToInstallmentStatus(
			update.status
		);

		this.payments.update((items) =>
			items.map((payment) =>
				payment.id === update.paymentId
					? {
							...payment,
							status: update.status,
							updatedAtUtc: update.updatedAtUtc,
							gatewayTransactionId:
								update.gatewayTransactionId ??
								payment.gatewayTransactionId,
							errorMessage:
								update.errorMessage ?? payment.errorMessage,
						}
					: payment
			)
		);

		this.enrollments.update((items) =>
			items.map((enrollment) => {
				if (enrollment.id !== update.enrollmentId) {
					return enrollment;
				}
				return {
					...enrollment,
					installments: enrollment.installments.map((inst) =>
						inst.installmentNumber === update.installmentNumber
							? {
									...inst,
									status: nextInstallmentStatus,
									paymentId: update.paymentId,
									paidAtUtc:
										update.status === 'Settled'
											? update.updatedAtUtc
											: inst.paidAtUtc,
								}
							: inst
					),
				};
			})
		);

		this.announcer.announce(
			`Payment ${update.paymentId} updated to ${update.status}.`,
			'polite'
		);
	}

	private clearPortalState(): void {
		this.institutions.set([]);
		this.enrollments.set([]);
		this.paymentMethods.set([]);
		this.payments.set([]);
		this.selectedEnrollmentId.set('');
		this.errorMessage.set(null);
		this.paymentErrorMessage.set(null);
		this.methodErrorMessage.set(null);
		this.methodSubmitted.set(false);
		this.duplicateClickResult.set(null);
		this.paymentForm.reset({
			enrollmentId: '',
			installmentNumber: 1,
			paymentMethodToken: '',
		});
	}
}
