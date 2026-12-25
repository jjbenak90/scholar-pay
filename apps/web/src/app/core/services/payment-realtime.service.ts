import {
	Injectable,
	InjectionToken,
	type OnDestroy,
	inject,
	signal,
} from '@angular/core';
import { HubConnectionBuilder, LogLevel } from '@microsoft/signalr';
import { Subject } from 'rxjs';
import { API_BASE_URLS } from '../constants/domain.constants';
import type { PaymentStatusUpdate } from '../models/domain.models';
import { AuthService } from './auth.service';

export type RealtimeConnectionState =
	'disconnected' | 'connecting' | 'connected' | 'reconnecting' | 'error';

export const PAYMENT_STATUS_CHANGED_EVENT = 'PaymentStatusChanged' as const;
export const MAX_RECENT_REALTIME_UPDATES = 25 as const;

export interface RealtimeHubConnection {
	start(): Promise<void>;
	stop(): Promise<void>;
	on(
		methodName: string,
		handler: (update: PaymentStatusUpdate) => void
	): void;
	onreconnecting(callback: (error?: Error) => void): void;
	onreconnected(callback: (connectionId?: string) => void): void;
	onclose(callback: (error?: Error) => void): void;
}

export type SignalRConnectionFactory = (
	hubUrl: string,
	accessTokenFactory: () => string
) => RealtimeHubConnection;

export function createDefaultSignalRConnection(
	hubUrl: string,
	accessTokenFactory: () => string
): RealtimeHubConnection {
	return new HubConnectionBuilder()
		.withUrl(hubUrl, { accessTokenFactory })
		.withAutomaticReconnect()
		.configureLogging(LogLevel.Warning)
		.build();
}

export const SIGNALR_CONNECTION_FACTORY =
	new InjectionToken<SignalRConnectionFactory>('SIGNALR_CONNECTION_FACTORY', {
		providedIn: 'root',
		factory: () => createDefaultSignalRConnection,
	});

@Injectable({ providedIn: 'root' })
export class PaymentRealtimeService implements OnDestroy {
	private readonly authService = inject(AuthService);
	private readonly createConnection = inject(SIGNALR_CONNECTION_FACTORY);

	private readonly _connectionState =
		signal<RealtimeConnectionState>('disconnected');
	private readonly _lastUpdate = signal<PaymentStatusUpdate | null>(null);
	private readonly _recentUpdates = signal<readonly PaymentStatusUpdate[]>(
		[]
	);
	private readonly _errorMessage = signal<string | null>(null);
	private readonly updatesSubject = new Subject<PaymentStatusUpdate>();

	private activeConnection: RealtimeHubConnection | null = null;

	readonly connectionState = this._connectionState.asReadonly();
	readonly lastUpdate = this._lastUpdate.asReadonly();
	readonly recentUpdates = this._recentUpdates.asReadonly();
	readonly errorMessage = this._errorMessage.asReadonly();
	readonly updates$ = this.updatesSubject.asObservable();

	async connect(): Promise<void> {
		const token = this.authService.token();
		if (!token) {
			await this.disconnect();
			return;
		}

		await this.disconnect();

		this._connectionState.set('connecting');
		this._errorMessage.set(null);

		const connection = this.createConnection(
			API_BASE_URLS.SIGNALR_HUB,
			() => this.authService.token() ?? token
		);

		connection.on(PAYMENT_STATUS_CHANGED_EVENT, (update) => {
			this._lastUpdate.set(update);
			this._recentUpdates.update((existing) =>
				[update, ...existing].slice(0, MAX_RECENT_REALTIME_UPDATES)
			);
			this.updatesSubject.next(update);
		});

		connection.onreconnecting(() => {
			this._connectionState.set('reconnecting');
		});

		connection.onreconnected(() => {
			this._connectionState.set('connected');
			this._errorMessage.set(null);
		});

		connection.onclose((error) => {
			if (this.activeConnection !== connection) {
				return;
			}

			this.activeConnection = null;
			if (error) {
				this._connectionState.set('error');
				this._errorMessage.set(error.message);
			} else {
				this._connectionState.set('disconnected');
			}
		});

		this.activeConnection = connection;

		try {
			await connection.start();
			if (this.activeConnection === connection) {
				this._connectionState.set('connected');
			}
		} catch (error: unknown) {
			if (this.activeConnection === connection) {
				this.activeConnection = null;
				this._connectionState.set('error');
				this._errorMessage.set(
					error instanceof Error
						? error.message
						: 'Unable to connect to live payment updates hub.'
				);
			}
		}
	}

	async disconnect(): Promise<void> {
		const existing = this.activeConnection;
		this.activeConnection = null;
		this._connectionState.set('disconnected');
		this._errorMessage.set(null);

		if (existing) {
			try {
				await existing.stop();
			} catch {
				// Ignore teardown errors when closing stale hub connections.
			}
		}
	}

	ngOnDestroy(): void {
		void this.disconnect();
		this.updatesSubject.complete();
	}
}
