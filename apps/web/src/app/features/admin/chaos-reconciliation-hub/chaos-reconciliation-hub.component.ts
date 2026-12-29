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
import { forkJoin, type Observable } from 'rxjs';
import {
	API_BASE_URLS,
	CHAOS_BOUNDS,
	DEFAULT_CHAOS_CONFIG,
	getExceptionBadge,
	getExceptionSeverityBadge,
	getExceptionStatusBadge,
} from '../../../core/constants/domain.constants';
import type {
	AuditAction,
	AuditEntry,
	ChaosSettings,
	ReconciliationExceptionRecord,
	ReconciliationExceptionSeverity,
	ReconciliationExceptionStatus,
	ReconciliationExceptionType,
	ReconciliationSummary,
	ReconciliationSweepResponse,
} from '../../../core/models/domain.models';
import { LiveAnnouncerService } from '../../../core/services/live-announcer.service';
import {
	ReconciliationApiService,
	type ReconciliationExceptionFilters,
} from '../../../core/services/reconciliation-api.service';
import {
	DrawerComponent,
	ScrollableRegionDirective,
	SegmentedControlComponent,
	StatusBadgeComponent,
	ToggleSwitchComponent,
	type SegmentedOption,
	type StatusBadgeTone,
} from '../../../primitives';
import { CentsPipe, formatCents } from '../../../shared/pipes/cents.pipe';
import { PluralizePipe, pluralize } from '../../../shared/pipes/pluralize.pipe';
import { PrettyJsonPipe } from '../../../shared/pipes/pretty-json.pipe';

export const FAILURE_RATE_STEP_PERCENT = 5 as const;
export const LATENCY_STEP_MS = 250 as const;
export const DRIFT_SLIDER_MAX_ABS_CENTS = 10_000 as const;
export const DRIFT_SLIDER_STEP_CENTS = 50 as const;
export const SWEEP_DEFAULT_GRACE_SECONDS = 0 as const;
export const AUDIT_LOG_DEFAULT_LIMIT = 25 as const;
export const MAX_TRIAGE_NOTES_LENGTH = 500 as const;

const REASON_CODE_REGEX = /^[A-Za-z0-9_-]{2,64}$/;

export type ExceptionStatusFilter = 'ALL' | ReconciliationExceptionStatus;
export type TriageActionKind = 'replay' | 'resolve' | 'dismiss';

export interface TriageReasonOption {
	readonly code: string;
	readonly label: string;
}

export const TRIAGE_REASON_OPTIONS: readonly TriageReasonOption[] = [
	{
		code: 'GATEWAY_OUTAGE_REPLAY',
		label: 'GATEWAY_OUTAGE_REPLAY — Gateway recovered; replay payment',
	},
	{
		code: 'MANUAL_BANK_VERIFICATION',
		label: 'MANUAL_BANK_VERIFICATION — Manually verified with bank/processor',
	},
	{
		code: 'PROCESSOR_FEE_ADJUSTMENT',
		label: 'PROCESSOR_FEE_ADJUSTMENT — Settlement fee/amount drift reconciled',
	},
	{
		code: 'DUPLICATE_REFUND_ISSUED',
		label: 'DUPLICATE_REFUND_ISSUED — Duplicate settlement refunded to payer',
	},
	{
		code: 'FALSE_POSITIVE_TEST_DATA',
		label: 'FALSE_POSITIVE_TEST_DATA — Synthetic chaos drill / false positive',
	},
	{
		code: 'OTHER_DOCUMENTED',
		label: 'OTHER_DOCUMENTED — Other reason documented in notes',
	},
] as const;

interface AuditBadgeConfig {
	readonly label: string;
	readonly icon: string;
	readonly tone: StatusBadgeTone;
}

const AUDIT_ACTION_BADGE_MAP: Readonly<Record<AuditAction, AuditBadgeConfig>> =
	{
		EXCEPTION_RAISED: {
			label: 'Exception Raised',
			icon: '⚠',
			tone: 'warning',
		},
		EXCEPTION_REPLAYED: {
			label: 'Replayed',
			icon: '↻',
			tone: 'accent',
		},
		EXCEPTION_RESOLVED: {
			label: 'Resolved',
			icon: '✓',
			tone: 'success',
		},
		EXCEPTION_DISMISSED: {
			label: 'Dismissed',
			icon: '−',
			tone: 'neutral',
		},
		RECONCILIATION_SWEEP_RUN: {
			label: 'Sweep Run',
			icon: '⇄',
			tone: 'info',
		},
		CHAOS_CONFIG_UPDATED: {
			label: 'Chaos Updated',
			icon: '⚡',
			tone: 'warning',
		},
	} as const;

export const EXCEPTION_STATUS_FILTER_OPTIONS: readonly SegmentedOption<ExceptionStatusFilter>[] =
	[
		{ value: 'ALL', label: 'All' },
		{ value: 'Open', label: 'Open' },
		{ value: 'Replayed', label: 'Replayed' },
		{ value: 'Resolved', label: 'Resolved' },
		{ value: 'Dismissed', label: 'Dismissed' },
	] as const;

export const EXCEPTION_TYPE_ORDER: readonly ReconciliationExceptionType[] = [
	'MISSING_SETTLEMENT',
	'DUPLICATE_CHARGE',
	'AMOUNT_MISMATCH',
	'ORPHAN_SETTLEMENT',
	'DLQ_FAILURE',
] as const;

export interface ChaosPreset {
	readonly id: string;
	readonly label: string;
	readonly description: string;
	readonly settings: ChaosSettings;
}

export const CHAOS_PRESETS: readonly ChaosPreset[] = [
	{
		id: 'outage-50',
		label: '50% Gateway 503 Outage',
		description: 'Exercises Polly exponential backoff and RabbitMQ DLQ.',
		settings: {
			gatewayFailureRatePercent: 50,
			gatewayLatencyMs: 500,
			injectDuplicateWebhook: false,
			dropSettlementWebhook: false,
			amountDriftCents: 0,
		},
	},
	{
		id: 'dropped-settlement',
		label: 'Drop Settlement Webhooks',
		description: 'Suppresses webhooks to trigger MISSING_SETTLEMENT.',
		settings: {
			gatewayFailureRatePercent: 0,
			gatewayLatencyMs: 0,
			injectDuplicateWebhook: false,
			dropSettlementWebhook: true,
			amountDriftCents: 0,
		},
	},
	{
		id: 'dup-and-drift',
		label: 'Duplicate Webhook + $5 Drift',
		description: 'Triggers DUPLICATE_CHARGE and AMOUNT_MISMATCH together.',
		settings: {
			gatewayFailureRatePercent: 0,
			gatewayLatencyMs: 0,
			injectDuplicateWebhook: true,
			dropSettlementWebhook: false,
			amountDriftCents: 500,
		},
	},
] as const;

const FAILURE_RATE_HINT =
	'Percentage of charge attempts returning HTTP 503 to exercise Polly retries and RabbitMQ DLQ.';
const LATENCY_HINT =
	'Extra artificial processor delay added before Gateway.Mock responds.';
const DRIFT_HINT =
	'Integer-cent variance injected into outbound settlement webhooks to trigger AMOUNT_MISMATCH.';

export function isChaosActive(settings: ChaosSettings): boolean {
	return (
		settings.gatewayFailureRatePercent > 0 ||
		settings.gatewayLatencyMs > 0 ||
		settings.injectDuplicateWebhook ||
		settings.dropSettlementWebhook ||
		settings.amountDriftCents !== 0
	);
}

export function formatFailureRateValueText(percent: number): string {
	if (percent <= 0) {
		return '0 percent failure rate, healthy';
	}
	return `${percent} percent HTTP 503 failure rate`;
}

export function formatLatencyValueText(latencyMs: number): string {
	if (latencyMs <= 0) {
		return 'No artificial delay';
	}
	return `${latencyMs.toLocaleString('en-US')} milliseconds artificial delay`;
}

export function formatDriftValueText(driftCents: number): string {
	if (driftCents === 0) {
		return 'No amount drift';
	}
	const prefix = driftCents > 0 ? '+' : '-';
	return `${prefix}${formatCents(Math.abs(driftCents))} settlement drift`;
}

function extractApiErrorMessage(error: unknown, fallback: string): string {
	if (error instanceof HttpErrorResponse) {
		const payload = error.error as Record<string, unknown> | null;
		if (payload && typeof payload['detail'] === 'string') {
			return payload['detail'];
		}
		if (payload && typeof payload['error'] === 'string') {
			return payload['error'];
		}
		if (payload && typeof payload['title'] === 'string') {
			return payload['title'];
		}
	}
	return fallback;
}

function areChaosSettingsEqual(a: ChaosSettings, b: ChaosSettings): boolean {
	return (
		a.gatewayFailureRatePercent === b.gatewayFailureRatePercent &&
		a.gatewayLatencyMs === b.gatewayLatencyMs &&
		a.injectDuplicateWebhook === b.injectDuplicateWebhook &&
		a.dropSettlementWebhook === b.dropSettlementWebhook &&
		a.amountDriftCents === b.amountDriftCents
	);
}

@Component({
	selector: 'app-chaos-reconciliation-hub',
	standalone: true,
	imports: [
		ReactiveFormsModule,
		DrawerComponent,
		ScrollableRegionDirective,
		SegmentedControlComponent,
		StatusBadgeComponent,
		ToggleSwitchComponent,
		CentsPipe,
		PluralizePipe,
		PrettyJsonPipe,
	],
	templateUrl: './chaos-reconciliation-hub.component.html',
	changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ChaosReconciliationHubComponent {
	private readonly reconciliationApi = inject(ReconciliationApiService);
	private readonly announcer = inject(LiveAnnouncerService);
	private readonly destroyRef = inject(DestroyRef);

	protected readonly aspireDashboardUrl = API_BASE_URLS.ASPIRE_DASHBOARD;
	protected readonly chaosBounds = CHAOS_BOUNDS;
	protected readonly failureRateStep = FAILURE_RATE_STEP_PERCENT;
	protected readonly latencyStep = LATENCY_STEP_MS;
	protected readonly driftSliderMaxAbs = DRIFT_SLIDER_MAX_ABS_CENTS;
	protected readonly driftSliderStep = DRIFT_SLIDER_STEP_CENTS;
	protected readonly presets = CHAOS_PRESETS;
	protected readonly exceptionTypeOrder = EXCEPTION_TYPE_ORDER;
	protected readonly statusFilterOptions = EXCEPTION_STATUS_FILTER_OPTIONS;
	protected readonly triageReasonOptions = TRIAGE_REASON_OPTIONS;
	protected readonly maxTriageNotesLength = MAX_TRIAGE_NOTES_LENGTH;

	protected readonly failureRateHint = FAILURE_RATE_HINT;
	protected readonly latencyHint = LATENCY_HINT;
	protected readonly driftHint = DRIFT_HINT;

	protected readonly failureRateAriaLabel = `Gateway 503 failure rate — ${FAILURE_RATE_HINT}`;
	protected readonly latencyAriaLabel = `Artificial gateway latency — ${LATENCY_HINT}`;
	protected readonly driftAriaLabel = `Settlement amount drift — ${DRIFT_HINT}`;

	protected readonly activeChaos = signal<ChaosSettings>({
		...DEFAULT_CHAOS_CONFIG,
	});
	protected readonly draftChaos = signal<ChaosSettings>({
		...DEFAULT_CHAOS_CONFIG,
	});
	protected readonly summary = signal<ReconciliationSummary | null>(null);
	protected readonly lastSweep = signal<ReconciliationSweepResponse | null>(
		null
	);
	protected readonly exceptions = signal<
		readonly ReconciliationExceptionRecord[]
	>([]);
	protected readonly auditEntries = signal<readonly AuditEntry[]>([]);

	protected readonly statusFilter = signal<ExceptionStatusFilter>('ALL');
	protected readonly typeFilter = signal<ReconciliationExceptionType | ''>(
		''
	);
	protected readonly paymentIdFilter = signal('');

	protected readonly selectedException =
		signal<ReconciliationExceptionRecord | null>(null);
	protected readonly lastInspectTrigger = signal<HTMLElement | null>(null);
	protected readonly copiedTraceId = signal<string | null>(null);

	protected readonly isLoading = signal(false);
	protected readonly isLoadingExceptions = signal(false);
	protected readonly isSavingChaos = signal(false);
	protected readonly isResettingChaos = signal(false);
	protected readonly isRunningSweep = signal(false);
	protected readonly activeTriageAction = signal<TriageActionKind | null>(
		null
	);
	protected readonly triageSubmitted = signal(false);

	protected readonly loadErrorMessage = signal<string | null>(null);
	protected readonly chaosErrorMessage = signal<string | null>(null);
	protected readonly sweepErrorMessage = signal<string | null>(null);
	protected readonly exceptionsErrorMessage = signal<string | null>(null);
	protected readonly drawerErrorMessage = signal<string | null>(null);
	protected readonly triageErrorMessage = signal<string | null>(null);

	protected readonly triageForm = new FormGroup({
		reasonCode: new FormControl('', {
			nonNullable: true,
			validators: [
				Validators.required,
				Validators.pattern(REASON_CODE_REGEX),
			],
		}),
		notes: new FormControl('', {
			nonNullable: true,
			validators: [Validators.maxLength(MAX_TRIAGE_NOTES_LENGTH)],
		}),
	});

	protected readonly chaosActive = computed(() =>
		isChaosActive(this.activeChaos())
	);

	protected readonly hasUnsavedChanges = computed(
		() => !areChaosSettingsEqual(this.activeChaos(), this.draftChaos())
	);

	protected readonly failureRateValueText = computed(() =>
		formatFailureRateValueText(this.draftChaos().gatewayFailureRatePercent)
	);

	protected readonly latencyValueText = computed(() =>
		formatLatencyValueText(this.draftChaos().gatewayLatencyMs)
	);

	protected readonly driftValueText = computed(() =>
		formatDriftValueText(this.draftChaos().amountDriftCents)
	);

	protected readonly hasActiveFilters = computed(
		() =>
			this.statusFilter() !== 'ALL' ||
			this.typeFilter() !== '' ||
			this.paymentIdFilter().trim().length > 0
	);

	protected readonly drawerOpen = computed(
		() => this.selectedException() !== null
	);

	protected readonly drawerTitle = computed(() => {
		const exc = this.selectedException();
		if (!exc) {
			return 'Reconciliation Diff';
		}
		return `Exception ${exc.id} — ${exc.paymentId}`;
	});

	protected readonly drawerDescription = computed(() => {
		const exc = this.selectedException();
		if (!exc) {
			return undefined;
		}
		return exc.summary;
	});

	protected readonly canTriageSelected = computed(() => {
		const status = this.selectedException()?.status;
		return status === 'Open' || status === 'Replayed';
	});

	protected readonly canReplaySelected = computed(
		() => this.selectedException()?.status === 'Open'
	);

	protected readonly isTriageBusy = computed(
		() => this.activeTriageAction() !== null
	);

	protected readonly isSelectedTerminal = computed(() => {
		const status = this.selectedException()?.status;
		return status === 'Resolved' || status === 'Dismissed';
	});

	constructor() {
		this.loadHubData();
	}

	protected getExceptionTypeBadge(type: ReconciliationExceptionType) {
		return getExceptionBadge(type);
	}

	protected getSeverityBadge(severity: ReconciliationExceptionSeverity) {
		return getExceptionSeverityBadge(severity);
	}

	protected getStatusBadge(status: ReconciliationExceptionStatus) {
		return getExceptionStatusBadge(status);
	}

	protected getAuditActionBadge(action: AuditAction): AuditBadgeConfig {
		return AUDIT_ACTION_BADGE_MAP[action];
	}

	protected getOpenCountForType(type: ReconciliationExceptionType): number {
		return this.summary()?.openByType[type] ?? 0;
	}

	protected isReasonCodeInvalid(): boolean {
		return (
			this.triageSubmitted() &&
			this.triageForm.controls.reasonCode.invalid
		);
	}

	protected isNotesInvalid(): boolean {
		return this.triageSubmitted() && this.triageForm.controls.notes.invalid;
	}

	protected handleRefresh(): void {
		if (this.isLoading()) {
			return;
		}
		this.loadHubData();
	}

	protected handleFailureRateInput(event: Event): void {
		const value = Number((event.target as HTMLInputElement).value);
		this.draftChaos.update((current) => ({
			...current,
			gatewayFailureRatePercent: value,
		}));
	}

	protected handleLatencyInput(event: Event): void {
		const value = Number((event.target as HTMLInputElement).value);
		this.draftChaos.update((current) => ({
			...current,
			gatewayLatencyMs: value,
		}));
	}

	protected handleDriftInput(event: Event): void {
		const value = Number((event.target as HTMLInputElement).value);
		this.draftChaos.update((current) => ({
			...current,
			amountDriftCents: value,
		}));
	}

	protected handleDuplicateToggle(enabled: boolean): void {
		this.draftChaos.update((current) => ({
			...current,
			injectDuplicateWebhook: enabled,
		}));
	}

	protected handleDropToggle(enabled: boolean): void {
		this.draftChaos.update((current) => ({
			...current,
			dropSettlementWebhook: enabled,
		}));
	}

	protected handleApplyPreset(preset: ChaosPreset): void {
		if (this.isSavingChaos() || this.isResettingChaos()) {
			return;
		}
		this.draftChaos.set({ ...preset.settings });
		this.persistChaosSettings(
			preset.settings,
			`Applied preset ${preset.label}.`
		);
	}

	protected handleApplyChaos(): void {
		if (this.isSavingChaos() || this.isResettingChaos()) {
			return;
		}
		const target = this.draftChaos();
		const statusLabel = isChaosActive(target)
			? 'Chaos fault injection updated.'
			: 'Chaos settings updated to healthy baseline.';
		this.persistChaosSettings(target, statusLabel);
	}

	protected handleResetChaos(): void {
		if (this.isResettingChaos() || this.isSavingChaos()) {
			return;
		}

		this.isResettingChaos.set(true);
		this.chaosErrorMessage.set(null);

		this.reconciliationApi
			.resetChaosSettings()
			.pipe(takeUntilDestroyed(this.destroyRef))
			.subscribe({
				next: (resetSettings) => {
					this.activeChaos.set(resetSettings);
					this.draftChaos.set({ ...resetSettings });
					this.isResettingChaos.set(false);
					this.announcer.announce(
						'Chaos simulator reset to healthy baseline.',
						'polite'
					);
					this.refreshAuditLog();
				},
				error: (error: unknown) => {
					const msg = extractApiErrorMessage(
						error,
						'Unable to reset Chaos Simulator settings.'
					);
					this.isResettingChaos.set(false);
					this.chaosErrorMessage.set(msg);
					this.announcer.announce(msg, 'assertive');
				},
			});
	}

	protected handleRunSweep(): void {
		if (this.isRunningSweep()) {
			return;
		}

		this.isRunningSweep.set(true);
		this.sweepErrorMessage.set(null);

		this.reconciliationApi
			.runSweep({ gracePeriodSeconds: SWEEP_DEFAULT_GRACE_SECONDS })
			.pipe(takeUntilDestroyed(this.destroyRef))
			.subscribe({
				next: (result) => {
					this.lastSweep.set(result);
					this.summary.set(result.summary);
					this.isRunningSweep.set(false);
					const raisedNoun = pluralize(
						result.newlyRaisedCount,
						'exception',
						'exceptions'
					);
					this.announcer.announce(
						`Reconciliation sweep completed: ${result.newlyRaisedCount} new ${raisedNoun} raised, ${result.autoResolvedCount} auto-resolved.`,
						'polite'
					);
					this.refreshExceptionsAndAudit();
				},
				error: (error: unknown) => {
					const msg = extractApiErrorMessage(
						error,
						'Unable to run reconciliation sweep.'
					);
					this.isRunningSweep.set(false);
					this.sweepErrorMessage.set(msg);
					this.announcer.announce(msg, 'assertive');
				},
			});
	}

	protected handleStatusFilterChange(
		nextStatus: ExceptionStatusFilter
	): void {
		this.statusFilter.set(nextStatus);
		this.fetchFilteredExceptions(true);
	}

	protected handleTypeFilterChange(event: Event): void {
		const nextType = (event.target as HTMLSelectElement).value as
			ReconciliationExceptionType | '';
		this.typeFilter.set(nextType);
		this.fetchFilteredExceptions(true);
	}

	protected handlePaymentIdInput(event: Event): void {
		this.paymentIdFilter.set((event.target as HTMLInputElement).value);
	}

	protected handleApplyFilters(event: Event): void {
		event.preventDefault();
		if (this.isLoadingExceptions()) {
			return;
		}
		this.fetchFilteredExceptions(true);
	}

	protected handleClearFilters(): void {
		if (this.isLoadingExceptions()) {
			return;
		}
		this.statusFilter.set('ALL');
		this.typeFilter.set('');
		this.paymentIdFilter.set('');
		this.fetchFilteredExceptions(true);
	}

	protected handleInspectException(
		exception: ReconciliationExceptionRecord,
		event?: Event
	): void {
		const trigger =
			event?.currentTarget instanceof HTMLElement
				? event.currentTarget
				: null;
		this.lastInspectTrigger.set(trigger);
		this.selectedException.set(exception);
		this.copiedTraceId.set(null);
		this.drawerErrorMessage.set(null);
		this.triageErrorMessage.set(null);
		this.triageSubmitted.set(false);
		this.triageForm.reset({ reasonCode: '', notes: '' });
	}

	protected handleCloseDrawer(): void {
		this.selectedException.set(null);
		this.copiedTraceId.set(null);
		this.drawerErrorMessage.set(null);
		this.triageErrorMessage.set(null);
		this.triageSubmitted.set(false);
	}

	protected async handleCopyTraceId(traceId: string): Promise<void> {
		this.drawerErrorMessage.set(null);
		try {
			if (
				typeof navigator !== 'undefined' &&
				navigator.clipboard?.writeText
			) {
				await navigator.clipboard.writeText(traceId);
			}
			this.copiedTraceId.set(traceId);
			this.announcer.announce(
				`Copied trace ID ${traceId} to clipboard.`,
				'polite'
			);
		} catch {
			const msg = 'Unable to copy trace ID to clipboard.';
			this.drawerErrorMessage.set(msg);
			this.announcer.announce(msg, 'assertive');
		}
	}

	protected handleTriageAction(action: TriageActionKind): void {
		if (this.isTriageBusy()) {
			return;
		}

		const target = this.selectedException();
		if (!target) {
			return;
		}

		this.triageSubmitted.set(true);
		this.triageForm.markAllAsTouched();
		if (this.triageForm.invalid) {
			const msg =
				'Select a mandatory audit reason code before executing a triage action.';
			this.triageErrorMessage.set(msg);
			this.announcer.announce(msg, 'assertive');
			return;
		}

		const raw = this.triageForm.getRawValue();
		const trimmedNotes = raw.notes.trim();
		const payload = {
			reasonCode: raw.reasonCode.trim(),
			notes: trimmedNotes.length > 0 ? trimmedNotes : null,
		};

		this.activeTriageAction.set(action);
		this.triageErrorMessage.set(null);

		this.executeTriageRequest(action, target.id, payload)
			.pipe(takeUntilDestroyed(this.destroyRef))
			.subscribe({
				next: (updated) => {
					this.selectedException.set(updated);
					this.exceptions.update((list) =>
						list.map((item) =>
							item.id === updated.id ? updated : item
						)
					);
					this.activeTriageAction.set(null);
					this.triageSubmitted.set(false);
					this.triageForm.reset({ reasonCode: '', notes: '' });

					this.announcer.announce(
						this.buildTriageSuccessMessage(action, updated),
						'polite'
					);
					this.refreshSummaryAndAudit();
				},
				error: (error: unknown) => {
					const msg = extractApiErrorMessage(
						error,
						`Unable to ${action} exception ${target.id}.`
					);
					this.activeTriageAction.set(null);
					this.triageErrorMessage.set(msg);
					this.announcer.announce(msg, 'assertive');
				},
			});
	}

	private executeTriageRequest(
		action: TriageActionKind,
		exceptionId: string,
		payload: { readonly reasonCode: string; readonly notes: string | null }
	): Observable<ReconciliationExceptionRecord> {
		switch (action) {
			case 'replay':
				return this.reconciliationApi.replayException(
					exceptionId,
					payload
				);
			case 'resolve':
				return this.reconciliationApi.resolveException(
					exceptionId,
					payload
				);
			case 'dismiss':
				return this.reconciliationApi.dismissException(
					exceptionId,
					payload
				);
		}
	}

	private buildTriageSuccessMessage(
		action: TriageActionKind,
		updated: ReconciliationExceptionRecord
	): string {
		switch (action) {
			case 'replay':
				return `Payment replay queued for exception ${updated.id} (${updated.paymentId}).`;
			case 'resolve':
				return `Exception ${updated.id} marked as Resolved.`;
			case 'dismiss':
				return `Exception ${updated.id} dismissed.`;
		}
	}

	private refreshSummaryAndAudit(): void {
		forkJoin({
			summary: this.reconciliationApi.getSummary(),
			auditEntries: this.reconciliationApi.getAuditEntries(
				undefined,
				AUDIT_LOG_DEFAULT_LIMIT
			),
		})
			.pipe(takeUntilDestroyed(this.destroyRef))
			.subscribe({
				next: ({ summary, auditEntries }) => {
					this.summary.set(summary);
					this.auditEntries.set(auditEntries);
				},
				error: () => {
					// Primary triage action already succeeded and updated state.
				},
			});
	}

	private buildCurrentFilters(): ReconciliationExceptionFilters {
		const status = this.statusFilter();
		return {
			status: status === 'ALL' ? '' : status,
			exceptionType: this.typeFilter(),
			paymentId: this.paymentIdFilter().trim(),
		};
	}

	private fetchFilteredExceptions(announceCount: boolean): void {
		this.isLoadingExceptions.set(true);
		this.exceptionsErrorMessage.set(null);

		this.reconciliationApi
			.getExceptions(this.buildCurrentFilters())
			.pipe(takeUntilDestroyed(this.destroyRef))
			.subscribe({
				next: (records) => {
					this.exceptions.set(records);
					this.isLoadingExceptions.set(false);
					if (announceCount) {
						const noun = pluralize(
							records.length,
							'reconciliation exception',
							'reconciliation exceptions'
						);
						this.announcer.announce(
							`Showing ${records.length} ${noun}.`,
							'polite'
						);
					}
				},
				error: (error: unknown) => {
					const msg = extractApiErrorMessage(
						error,
						'Unable to load reconciliation exceptions.'
					);
					this.isLoadingExceptions.set(false);
					this.exceptionsErrorMessage.set(msg);
					this.announcer.announce(msg, 'assertive');
				},
			});
	}

	private persistChaosSettings(
		settings: ChaosSettings,
		successMessage: string
	): void {
		this.isSavingChaos.set(true);
		this.chaosErrorMessage.set(null);

		this.reconciliationApi
			.updateChaosSettings(settings)
			.pipe(takeUntilDestroyed(this.destroyRef))
			.subscribe({
				next: (saved) => {
					this.activeChaos.set(saved);
					this.draftChaos.set({ ...saved });
					this.isSavingChaos.set(false);
					this.announcer.announce(successMessage, 'polite');
					this.refreshAuditLog();
				},
				error: (error: unknown) => {
					const msg = extractApiErrorMessage(
						error,
						'Unable to update Chaos Simulator settings. Ensure Reconciliation API and Gateway Mock are running.'
					);
					this.isSavingChaos.set(false);
					this.chaosErrorMessage.set(msg);
					this.announcer.announce(msg, 'assertive');
				},
			});
	}

	private refreshAuditLog(): void {
		this.reconciliationApi
			.getAuditEntries(undefined, AUDIT_LOG_DEFAULT_LIMIT)
			.pipe(takeUntilDestroyed(this.destroyRef))
			.subscribe({
				next: (entries) => {
					this.auditEntries.set(entries);
				},
				error: () => {
					// Background audit refresh stays non-blocking on primary actions.
				},
			});
	}

	private refreshExceptionsAndAudit(): void {
		forkJoin({
			exceptions: this.reconciliationApi.getExceptions(
				this.buildCurrentFilters()
			),
			auditEntries: this.reconciliationApi.getAuditEntries(
				undefined,
				AUDIT_LOG_DEFAULT_LIMIT
			),
		})
			.pipe(takeUntilDestroyed(this.destroyRef))
			.subscribe({
				next: ({ exceptions, auditEntries }) => {
					this.exceptions.set(exceptions);
					this.auditEntries.set(auditEntries);
				},
				error: () => {
					// Primary sweep result is already displayed.
				},
			});
	}

	private loadHubData(): void {
		this.isLoading.set(true);
		this.loadErrorMessage.set(null);

		forkJoin({
			chaos: this.reconciliationApi.getChaosSettings(),
			summary: this.reconciliationApi.getSummary(),
			exceptions: this.reconciliationApi.getExceptions(
				this.buildCurrentFilters()
			),
			auditEntries: this.reconciliationApi.getAuditEntries(
				undefined,
				AUDIT_LOG_DEFAULT_LIMIT
			),
		})
			.pipe(takeUntilDestroyed(this.destroyRef))
			.subscribe({
				next: ({ chaos, summary, exceptions, auditEntries }) => {
					this.activeChaos.set(chaos);
					this.draftChaos.set({ ...chaos });
					this.summary.set(summary);
					this.exceptions.set(exceptions);
					this.auditEntries.set(auditEntries);
					this.isLoading.set(false);
					const exceptionNoun = pluralize(
						summary.openExceptionCount,
						'open exception',
						'open exceptions'
					);
					this.announcer.announce(
						`Loaded reconciliation telemetry: ${summary.openExceptionCount} ${exceptionNoun}.`,
						'polite'
					);
				},
				error: (error: unknown) => {
					const msg = extractApiErrorMessage(
						error,
						'Unable to load Chaos Simulator and reconciliation telemetry. Ensure Reconciliation API and Gateway Mock are running.'
					);
					this.isLoading.set(false);
					this.loadErrorMessage.set(msg);
					this.announcer.announce(msg, 'assertive');
				},
			});
	}
}
