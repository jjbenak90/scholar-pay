import { Injectable, type OnDestroy, signal } from '@angular/core';

export type AnnouncementPoliteness = 'polite' | 'assertive';

export const DEFAULT_REANNOUNCE_DELAY_MS = 20 as const;

interface ChannelState {
	lastMessage: string;
	timerId: ReturnType<typeof setTimeout> | null;
}

/**
 * Application-wide Angular Signal service feeding the app shell's inline
 * `role="status"` and `role="alert"` live regions.
 * Follows `@jjbenak/accessible-ui-primitives` `useLiveAnnouncement` speech hygiene:
 * routes polite and assertive channels independently, trims whitespace, and cycles
 * identical repeated messages through a 20ms empty clear so Windows Narrator and NVDA
 * reliably announce consecutive duplicate updates.
 */
@Injectable({ providedIn: 'root' })
export class LiveAnnouncerService implements OnDestroy {
	private readonly _politeMessage = signal('');
	private readonly _assertiveMessage = signal('');

	private readonly politeChannel: ChannelState = {
		lastMessage: '',
		timerId: null,
	};
	private readonly assertiveChannel: ChannelState = {
		lastMessage: '',
		timerId: null,
	};

	readonly politeMessage = this._politeMessage.asReadonly();
	readonly assertiveMessage = this._assertiveMessage.asReadonly();

	announce(
		message: string,
		politeness: AnnouncementPoliteness = 'polite',
		reannounceDelayMs: number = DEFAULT_REANNOUNCE_DELAY_MS
	): void {
		if (politeness === 'assertive') {
			this.setChannelMessage(
				message,
				(next) => this._assertiveMessage.set(next),
				this.assertiveChannel,
				reannounceDelayMs
			);
			return;
		}

		this.setChannelMessage(
			message,
			(next) => this._politeMessage.set(next),
			this.politeChannel,
			reannounceDelayMs
		);
	}

	clearAnnouncements(): void {
		this.clearChannelTimeout(this.politeChannel);
		this.clearChannelTimeout(this.assertiveChannel);
		this.politeChannel.lastMessage = '';
		this.assertiveChannel.lastMessage = '';
		this._politeMessage.set('');
		this._assertiveMessage.set('');
	}

	ngOnDestroy(): void {
		this.clearChannelTimeout(this.politeChannel);
		this.clearChannelTimeout(this.assertiveChannel);
	}

	private setChannelMessage(
		rawMessage: string,
		setter: (value: string) => void,
		channel: ChannelState,
		reannounceDelayMs: number
	): void {
		const trimmed = rawMessage.trim();
		if (!trimmed) {
			return;
		}

		this.clearChannelTimeout(channel);

		if (channel.lastMessage === trimmed) {
			setter('');
			channel.timerId = setTimeout(() => {
				channel.timerId = null;
				setter(trimmed);
			}, reannounceDelayMs);
			return;
		}

		channel.lastMessage = trimmed;
		setter(trimmed);
	}

	private clearChannelTimeout(channel: ChannelState): void {
		if (channel.timerId !== null) {
			clearTimeout(channel.timerId);
			channel.timerId = null;
		}
	}
}
