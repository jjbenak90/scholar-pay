import {
	ChangeDetectionStrategy,
	Component,
	DestroyRef,
	computed,
	effect,
	inject,
	signal,
} from '@angular/core';
import {
	Router,
	RouterLink,
	RouterLinkActive,
	RouterOutlet,
} from '@angular/router';
import type { UserRole } from './core/models/domain.models';
import { AuthService } from './core/services/auth.service';
import { LiveAnnouncerService } from './core/services/live-announcer.service';
import {
	PaymentRealtimeService,
	type RealtimeConnectionState,
} from './core/services/payment-realtime.service';
import {
	SegmentedControlComponent,
	type SegmentedOption,
	StatusBadgeComponent,
	type StatusBadgeTone,
} from './primitives';

interface BadgeDisplay {
	readonly label: string;
	readonly icon: string;
	readonly tone: StatusBadgeTone;
}

const PERSONA_OPTIONS: readonly SegmentedOption<UserRole>[] = [
	{ value: 'Family', label: 'Family' },
	{ value: 'Admin', label: 'Admin' },
] as const;

const REALTIME_BADGE_MAP: Readonly<
	Record<RealtimeConnectionState, BadgeDisplay>
> = {
	disconnected: { label: 'Live Offline', icon: '○', tone: 'neutral' },
	connecting: { label: 'Connecting', icon: '◔', tone: 'info' },
	connected: { label: 'Live Connected', icon: '●', tone: 'success' },
	reconnecting: { label: 'Reconnecting', icon: '↻', tone: 'warning' },
	error: { label: 'Live Error', icon: '✕', tone: 'danger' },
} as const;

const MAIN_CONTENT_ID = 'main-content' as const;
const PERSONA_ANNOUNCE_DELAY_MS = 150 as const;
const DEFAULT_STATUS_MESSAGE =
	'Select Family or Admin to sign in with a demo persona.';

@Component({
	selector: 'app-root',
	imports: [
		RouterOutlet,
		RouterLink,
		RouterLinkActive,
		SegmentedControlComponent,
		StatusBadgeComponent,
	],
	templateUrl: './app.html',
	changeDetection: ChangeDetectionStrategy.OnPush,
})
export class App {
	protected readonly authService = inject(AuthService);
	protected readonly realtimeService = inject(PaymentRealtimeService);
	protected readonly announcer = inject(LiveAnnouncerService);
	private readonly router = inject(Router);
	private readonly destroyRef = inject(DestroyRef);
	private personaAnnounceTimer: ReturnType<typeof setTimeout> | null = null;

	protected readonly appName = signal('ScholarPay');
	protected readonly personaOptions = PERSONA_OPTIONS;

	protected readonly sessionBadge = computed<BadgeDisplay>(() => {
		const role = this.authService.role();
		if (role === 'Admin') {
			return { label: 'Admin', icon: '◆', tone: 'info' };
		}
		if (role === 'Family') {
			return { label: 'Family', icon: '●', tone: 'success' };
		}
		return { label: 'Signed Out', icon: '○', tone: 'neutral' };
	});

	protected readonly realtimeBadge = computed<BadgeDisplay>(
		() => REALTIME_BADGE_MAP[this.realtimeService.connectionState()]
	);

	protected readonly shellSummary = computed(() => {
		const session = this.authService.session();
		if (!session) {
			return DEFAULT_STATUS_MESSAGE;
		}
		return `Signed in as ${session.displayName} (${session.role}).`;
	});

	constructor() {
		this.announcer.announce(DEFAULT_STATUS_MESSAGE, 'polite');
		this.destroyRef.onDestroy(() => {
			if (this.personaAnnounceTimer !== null) {
				clearTimeout(this.personaAnnounceTimer);
				this.personaAnnounceTimer = null;
			}
		});
		effect(() => {
			if (this.authService.session()) {
				void this.realtimeService.connect();
				return;
			}
			void this.realtimeService.disconnect();
		});
	}

	protected handleSkipToMain(event: MouseEvent): void {
		const mainElement = document.getElementById(MAIN_CONTENT_ID);
		if (!mainElement) {
			return;
		}

		event.preventDefault();
		mainElement.scrollIntoView?.({ block: 'nearest' });
		mainElement.focus({ preventScroll: true });
	}

	protected handlePersonaChange(role: UserRole): void {
		if (this.authService.isLoading()) {
			return;
		}
		this.authService.switchPersona(role).subscribe({
			next: (session) => {
				const destination =
					role === 'Admin' ? '/admin/reconciliation' : '/family';
				void this.router.navigateByUrl(destination);
				if (this.personaAnnounceTimer !== null) {
					clearTimeout(this.personaAnnounceTimer);
				}
				this.personaAnnounceTimer = setTimeout(() => {
					this.personaAnnounceTimer = null;
					this.announcer.announce(
						`Signed in as ${session.displayName} (${session.role}).`,
						'polite'
					);
				}, PERSONA_ANNOUNCE_DELAY_MS);
			},
			error: () => {
				const message =
					this.authService.errorMessage() ??
					`Unable to switch to ${role} persona.`;
				this.announcer.announce(message, 'assertive');
			},
		});
	}

	protected handleSignOut(): void {
		this.authService.clearSession();
		void this.router.navigateByUrl('/family');
		this.announcer.announce(
			'Signed out. Select Family or Admin to sign in with a demo persona.',
			'polite'
		);
	}
}
