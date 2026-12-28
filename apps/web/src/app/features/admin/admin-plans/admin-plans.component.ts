import { HttpErrorResponse } from '@angular/common/http';
import {
	ChangeDetectionStrategy,
	Component,
	DestroyRef,
	computed,
	inject,
	signal,
} from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import {
	FormControl,
	FormGroup,
	ReactiveFormsModule,
	Validators,
} from '@angular/forms';
import { forkJoin } from 'rxjs';
import type {
	AutopayBatchResult,
	Institution,
	InstitutionType,
	PaymentPlanTemplate,
} from '../../../core/models/domain.models';
import { BillingApiService } from '../../../core/services/billing-api.service';
import { LiveAnnouncerService } from '../../../core/services/live-announcer.service';
import {
	SegmentedControlComponent,
	type SegmentedOption,
	StatusBadgeComponent,
	ToggleSwitchComponent,
} from '../../../primitives';
import { CentsPipe, formatCents } from '../../../shared/pipes/cents.pipe';

export type InstitutionTypeFilter = 'All' | InstitutionType;

export const MIN_INSTALLMENT_COUNT = 1 as const;
export const MAX_INSTALLMENT_COUNT = 24 as const;
export const DEFAULT_INSTALLMENT_COUNT = 10 as const;
export const MAX_PLAN_NAME_LENGTH = 80 as const;
export const MAX_PLAN_DESCRIPTION_LENGTH = 240 as const;
export const FILTER_ANNOUNCE_DELAY_MS = 150 as const;

const DOLLARS_PATTERN = /^\d+(?:\.\d{1,2})?$/;
const CENTS_PER_DOLLAR = 100 as const;
const FILTER_OPTIONS: readonly SegmentedOption<InstitutionTypeFilter>[] = [
	{ value: 'All', label: 'All Institutions' },
	{ value: 'K12', label: 'K-12' },
	{ value: 'HigherEd', label: 'Higher-Ed' },
] as const;

/**
 * Parses a USD dollar string into exact integer cents without floating-point drift.
 * Accepts whole numbers or 1-2 decimal places (e.g. "8400", "8400.5", "19.99").
 * Returns null for negative, malformed, or non-finite inputs.
 */
export function parseDollarsToCents(raw: string): number | null {
	const cleaned = raw.trim().replaceAll(',', '').replace(/^\$/, '');
	if (!cleaned || !DOLLARS_PATTERN.test(cleaned)) {
		return null;
	}

	const [wholePart, fractionPart = ''] = cleaned.split('.');
	const paddedFraction = fractionPart.padEnd(2, '0');
	const dollars = Number.parseInt(wholePart, 10);
	const cents = Number.parseInt(paddedFraction, 10);
	if (!Number.isSafeInteger(dollars) || !Number.isSafeInteger(cents)) {
		return null;
	}

	const total = dollars * CENTS_PER_DOLLAR + cents;
	return Number.isSafeInteger(total) ? total : null;
}

function pluralize(count: number, singular: string, plural: string): string {
	return count === 1 ? singular : plural;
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

@Component({
	selector: 'app-admin-plans',
	standalone: true,
	imports: [
		ReactiveFormsModule,
		SegmentedControlComponent,
		StatusBadgeComponent,
		ToggleSwitchComponent,
		CentsPipe,
	],
	templateUrl: './admin-plans.component.html',
	changeDetection: ChangeDetectionStrategy.OnPush,
})
export class AdminPlansComponent {
	private readonly billingApi = inject(BillingApiService);
	private readonly announcer = inject(LiveAnnouncerService);
	private readonly destroyRef = inject(DestroyRef);
	private filterAnnounceTimer: ReturnType<typeof setTimeout> | null = null;

	protected readonly filterOptions = FILTER_OPTIONS;
	protected readonly minInstallments = MIN_INSTALLMENT_COUNT;
	protected readonly maxInstallments = MAX_INSTALLMENT_COUNT;

	protected readonly institutions = signal<readonly Institution[]>([]);
	protected readonly plans = signal<readonly PaymentPlanTemplate[]>([]);
	protected readonly selectedTypeFilter =
		signal<InstitutionTypeFilter>('All');

	protected readonly isLoading = signal(false);
	protected readonly isCreatingPlan = signal(false);
	protected readonly isRunningAutopay = signal(false);
	protected readonly planFormSubmitted = signal(false);

	protected readonly loadErrorMessage = signal<string | null>(null);
	protected readonly createErrorMessage = signal<string | null>(null);
	protected readonly autopayErrorMessage = signal<string | null>(null);
	protected readonly autopayResult = signal<AutopayBatchResult | null>(null);
	protected readonly allowAutopay = signal(true);

	protected readonly planForm = new FormGroup({
		institutionId: new FormControl('', {
			nonNullable: true,
			validators: [Validators.required],
		}),
		name: new FormControl('', {
			nonNullable: true,
			validators: [
				Validators.required,
				Validators.maxLength(MAX_PLAN_NAME_LENGTH),
			],
		}),
		description: new FormControl('', {
			nonNullable: true,
			validators: [Validators.maxLength(MAX_PLAN_DESCRIPTION_LENGTH)],
		}),
		totalTuitionDollars: new FormControl('8400.00', {
			nonNullable: true,
			validators: [Validators.required],
		}),
		enrollmentFeeDollars: new FormControl('45.00', {
			nonNullable: true,
			validators: [Validators.required],
		}),
		installmentCount: new FormControl(DEFAULT_INSTALLMENT_COUNT, {
			nonNullable: true,
			validators: [
				Validators.required,
				Validators.min(MIN_INSTALLMENT_COUNT),
				Validators.max(MAX_INSTALLMENT_COUNT),
			],
		}),
	});

	private readonly tuitionInputValue = signal('8400.00');
	private readonly feeInputValue = signal('45.00');
	private readonly countInputValue = signal<number>(
		DEFAULT_INSTALLMENT_COUNT
	);

	protected readonly institutionLookup = computed<
		Readonly<Record<string, Institution>>
	>(() => {
		const map: Record<string, Institution> = {};
		for (const inst of this.institutions()) {
			map[inst.id] = inst;
		}
		return map;
	});

	protected readonly filteredPlans = computed<readonly PaymentPlanTemplate[]>(
		() => {
			const filter = this.selectedTypeFilter();
			const lookup = this.institutionLookup();
			if (filter === 'All') {
				return this.plans();
			}

			return this.plans().filter(
				(plan) => lookup[plan.institutionId]?.institutionType === filter
			);
		}
	);

	protected readonly previewSummary = computed(() => {
		const tuitionCents = parseDollarsToCents(this.tuitionInputValue());
		const feeCents = parseDollarsToCents(this.feeInputValue());
		const count = Number(this.countInputValue());
		if (
			tuitionCents === null ||
			tuitionCents <= 0 ||
			feeCents === null ||
			feeCents < 0 ||
			!Number.isInteger(count) ||
			count < MIN_INSTALLMENT_COUNT ||
			count > MAX_INSTALLMENT_COUNT
		) {
			return null;
		}

		const totalCents = tuitionCents + feeCents;
		return {
			totalCents,
			perInstallmentCents: Math.floor(totalCents / count),
			remainderCents: totalCents % count,
			installmentCount: count,
		};
	});

	constructor() {
		this.planForm.controls.totalTuitionDollars.valueChanges
			.pipe(takeUntilDestroyed(this.destroyRef))
			.subscribe((value) => this.tuitionInputValue.set(value));

		this.planForm.controls.enrollmentFeeDollars.valueChanges
			.pipe(takeUntilDestroyed(this.destroyRef))
			.subscribe((value) => this.feeInputValue.set(value));

		this.planForm.controls.installmentCount.valueChanges
			.pipe(takeUntilDestroyed(this.destroyRef))
			.subscribe((value) => this.countInputValue.set(Number(value)));

		this.destroyRef.onDestroy(() => {
			if (this.filterAnnounceTimer !== null) {
				clearTimeout(this.filterAnnounceTimer);
				this.filterAnnounceTimer = null;
			}
		});

		this.loadData();
	}

	protected getInstitution(institutionId: string): Institution | undefined {
		return this.institutionLookup()[institutionId];
	}

	protected getInstitutionTypeLabel(
		type: InstitutionType | undefined
	): string {
		if (type === 'K12') {
			return 'K-12';
		}
		if (type === 'HigherEd') {
			return 'Higher-Ed';
		}
		return 'Institution';
	}

	protected isNameInvalid(): boolean {
		return (
			this.planFormSubmitted() &&
			this.planForm.controls.name.value.trim().length === 0
		);
	}

	protected isTuitionInvalid(): boolean {
		if (!this.planFormSubmitted()) {
			return false;
		}
		const parsed = parseDollarsToCents(
			this.planForm.controls.totalTuitionDollars.value
		);
		return parsed === null || parsed <= 0;
	}

	protected isFeeInvalid(): boolean {
		if (!this.planFormSubmitted()) {
			return false;
		}
		const parsed = parseDollarsToCents(
			this.planForm.controls.enrollmentFeeDollars.value
		);
		return parsed === null || parsed < 0;
	}

	protected isInstallmentCountInvalid(): boolean {
		if (!this.planFormSubmitted()) {
			return false;
		}
		const count = Number(this.planForm.controls.installmentCount.value);
		return (
			!Number.isInteger(count) ||
			count < MIN_INSTALLMENT_COUNT ||
			count > MAX_INSTALLMENT_COUNT
		);
	}

	protected handleFilterChange(nextFilter: InstitutionTypeFilter): void {
		this.selectedTypeFilter.set(nextFilter);
		const count = this.filteredPlans().length;
		const noun = pluralize(
			count,
			'payment plan template',
			'payment plan templates'
		);
		const scope =
			nextFilter === 'All'
				? 'all institutions'
				: this.getInstitutionTypeLabel(nextFilter);

		if (this.filterAnnounceTimer !== null) {
			clearTimeout(this.filterAnnounceTimer);
		}

		// Delay polite status update past Chrome's current AX paint frame so NVDA/Narrator
		// announce the button's "pressed" state change before reading the filtered count.
		this.filterAnnounceTimer = setTimeout(() => {
			this.filterAnnounceTimer = null;
			this.announcer.announce(
				`Showing ${count} ${noun} for ${scope}.`,
				'polite'
			);
		}, FILTER_ANNOUNCE_DELAY_MS);
	}

	protected handleRefresh(): void {
		if (this.isLoading()) {
			return;
		}
		this.loadData();
	}

	protected handleAllowAutopayToggle(enabled: boolean): void {
		this.allowAutopay.set(enabled);
	}

	protected handleCreatePlan(): void {
		if (this.isCreatingPlan() || this.institutions().length === 0) {
			return;
		}
		this.planFormSubmitted.set(true);
		this.planForm.markAllAsTouched();
		this.createErrorMessage.set(null);

		const raw = this.planForm.getRawValue();
		const trimmedInstitutionId = raw.institutionId.trim();
		const trimmedName = raw.name.trim();
		const tuitionCents = parseDollarsToCents(raw.totalTuitionDollars);
		const feeCents = parseDollarsToCents(raw.enrollmentFeeDollars);
		const installmentCount = Number(raw.installmentCount);

		if (
			!trimmedInstitutionId ||
			!trimmedName ||
			tuitionCents === null ||
			tuitionCents <= 0 ||
			feeCents === null ||
			feeCents < 0 ||
			!Number.isInteger(installmentCount) ||
			installmentCount < MIN_INSTALLMENT_COUNT ||
			installmentCount > MAX_INSTALLMENT_COUNT ||
			tuitionCents + feeCents < installmentCount
		) {
			const msg =
				'Fix highlighted fields: enter a plan name, tuition greater than $0.00, non-negative fee, and 1 to 24 installments.';
			this.createErrorMessage.set(msg);
			this.announcer.announce(msg, 'assertive');
			return;
		}

		this.isCreatingPlan.set(true);

		this.billingApi
			.createPlan({
				institutionId: trimmedInstitutionId,
				name: trimmedName,
				description: raw.description.trim(),
				totalTuitionCents: tuitionCents,
				enrollmentFeeCents: feeCents,
				installmentCount,
				allowAutopay: this.allowAutopay(),
			})
			.pipe(takeUntilDestroyed(this.destroyRef))
			.subscribe({
				next: (created) => {
					this.plans.update((existing) => [created, ...existing]);
					this.planForm.reset({
						institutionId: trimmedInstitutionId,
						name: '',
						description: '',
						totalTuitionDollars: '8400.00',
						enrollmentFeeDollars: '45.00',
						installmentCount: DEFAULT_INSTALLMENT_COUNT,
					});
					this.tuitionInputValue.set('8400.00');
					this.feeInputValue.set('45.00');
					this.countInputValue.set(DEFAULT_INSTALLMENT_COUNT);
					this.allowAutopay.set(true);
					this.planFormSubmitted.set(false);
					this.isCreatingPlan.set(false);
					this.announcer.announce(
						`Created plan ${created.name} (${formatCents(created.totalTuitionCents + created.enrollmentFeeCents)} across ${created.installmentCount} installments).`,
						'polite'
					);
				},
				error: (error: unknown) => {
					const msg = extractApiErrorMessage(
						error,
						'Unable to create tuition payment plan template.'
					);
					this.isCreatingPlan.set(false);
					this.createErrorMessage.set(msg);
					this.announcer.announce(msg, 'assertive');
				},
			});
	}

	protected handleRunAutopayBatch(): void {
		if (this.isRunningAutopay()) {
			return;
		}
		this.isRunningAutopay.set(true);
		this.autopayErrorMessage.set(null);

		this.billingApi
			.runAutopayBatch()
			.pipe(takeUntilDestroyed(this.destroyRef))
			.subscribe({
				next: (result) => {
					this.autopayResult.set(result);
					this.isRunningAutopay.set(false);
					const paymentNoun = pluralize(
						result.queuedCount,
						'payment',
						'payments'
					);
					this.announcer.announce(
						`Autopay sweep completed: ${result.queuedCount} ${paymentNoun} queued, ${result.skippedCount} skipped.`,
						'polite'
					);
				},
				error: (error: unknown) => {
					const msg = extractApiErrorMessage(
						error,
						'Unable to run Autopay batch sweep.'
					);
					this.isRunningAutopay.set(false);
					this.autopayErrorMessage.set(msg);
					this.announcer.announce(msg, 'assertive');
				},
			});
	}

	private loadData(): void {
		this.isLoading.set(true);
		this.loadErrorMessage.set(null);

		forkJoin({
			institutions: this.billingApi.getInstitutions(),
			plans: this.billingApi.getPlans(),
		})
			.pipe(takeUntilDestroyed(this.destroyRef))
			.subscribe({
				next: ({ institutions, plans }) => {
					this.institutions.set(institutions);
					this.plans.set(plans);
					if (
						!this.planForm.controls.institutionId.value &&
						institutions.length > 0
					) {
						this.planForm.controls.institutionId.setValue(
							institutions[0].id
						);
					}
					this.isLoading.set(false);
					const planNoun = pluralize(
						plans.length,
						'payment plan template',
						'payment plan templates'
					);
					const instNoun = pluralize(
						institutions.length,
						'institution',
						'institutions'
					);
					this.announcer.announce(
						`Loaded ${plans.length} ${planNoun} across ${institutions.length} ${instNoun}.`,
						'polite'
					);
				},
				error: (error: unknown) => {
					const msg = extractApiErrorMessage(
						error,
						'Unable to load institutions and tuition plan templates from Billing API.'
					);
					this.isLoading.set(false);
					this.loadErrorMessage.set(msg);
					this.announcer.announce(msg, 'assertive');
				},
			});
	}
}
