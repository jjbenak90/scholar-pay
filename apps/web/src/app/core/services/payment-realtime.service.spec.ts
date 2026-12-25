import { provideHttpClient } from '@angular/common/http';
import {
	HttpTestingController,
	provideHttpClientTesting,
} from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { API_BASE_URLS } from '../constants/domain.constants';
import type { PaymentStatusUpdate } from '../models/domain.models';
import { AuthService } from './auth.service';
import {
	MAX_RECENT_REALTIME_UPDATES,
	PAYMENT_STATUS_CHANGED_EVENT,
	PaymentRealtimeService,
	type RealtimeHubConnection,
	SIGNALR_CONNECTION_FACTORY,
	createDefaultSignalRConnection,
} from './payment-realtime.service';

class FakeHubConnection implements RealtimeHubConnection {
	startMock = vi.fn<() => Promise<void>>().mockResolvedValue(undefined);
	stopMock = vi.fn<() => Promise<void>>().mockResolvedValue(undefined);
	private readonly handlers = new Map<
		string,
		(update: PaymentStatusUpdate) => void
	>();
	private reconnectingCallback?: (error?: Error) => void;
	private reconnectedCallback?: (connectionId?: string) => void;
	private closeCallback?: (error?: Error) => void;

	start(): Promise<void> {
		return this.startMock();
	}

	stop(): Promise<void> {
		return this.stopMock();
	}

	on(
		methodName: string,
		handler: (update: PaymentStatusUpdate) => void
	): void {
		this.handlers.set(methodName, handler);
	}

	onreconnecting(callback: (error?: Error) => void): void {
		this.reconnectingCallback = callback;
	}

	onreconnected(callback: (connectionId?: string) => void): void {
		this.reconnectedCallback = callback;
	}

	onclose(callback: (error?: Error) => void): void {
		this.closeCallback = callback;
	}

	emitStatusChange(update: PaymentStatusUpdate): void {
		this.handlers.get(PAYMENT_STATUS_CHANGED_EVENT)?.(update);
	}

	triggerReconnecting(error?: Error): void {
		this.reconnectingCallback?.(error);
	}

	triggerReconnected(connectionId?: string): void {
		this.reconnectedCallback?.(connectionId);
	}

	triggerClose(error?: Error): void {
		this.closeCallback?.(error);
	}
}

function makePaymentUpdate(
	overrides: Partial<PaymentStatusUpdate> = {}
): PaymentStatusUpdate {
	return {
		paymentId: 'PAY-LIVE-001',
		enrollmentId: 'ENR-001',
		installmentNumber: 1,
		status: 'Settled',
		updatedAtUtc: '2026-12-25T15:00:00Z',
		gatewayTransactionId: 'GW-LIVE-001',
		...overrides,
	};
}

describe('PaymentRealtimeService', () => {
	let service: PaymentRealtimeService;
	let authService: AuthService;
	let httpTesting: HttpTestingController;
	let createdConnections: FakeHubConnection[];
	let capturedUrls: string[];
	let capturedTokenFactories: (() => string)[];

	beforeEach(() => {
		sessionStorage.clear();
		createdConnections = [];
		capturedUrls = [];
		capturedTokenFactories = [];

		TestBed.configureTestingModule({
			providers: [
				provideHttpClient(),
				provideHttpClientTesting(),
				{
					provide: SIGNALR_CONNECTION_FACTORY,
					useValue: (url: string, tokenFactory: () => string) => {
						const fake = new FakeHubConnection();
						createdConnections.push(fake);
						capturedUrls.push(url);
						capturedTokenFactories.push(tokenFactory);
						return fake;
					},
				},
			],
		});

		service = TestBed.inject(PaymentRealtimeService);
		authService = TestBed.inject(AuthService);
		httpTesting = TestBed.inject(HttpTestingController);
	});

	afterEach(() => {
		httpTesting.verify();
		sessionStorage.clear();
	});

	function signIn(token = 'jwt-live-token'): void {
		authService.switchPersona('Family').subscribe();
		httpTesting
			.expectOne(`${API_BASE_URLS.BILLING}/api/auth/demo-token`)
			.flush({
				token,
				role: 'Family',
				userId: 'fam-001',
				displayName: 'Jordan Rivera',
				email: 'jordan.rivera@example.com',
			});
	}

	it('stays disconnected and creates no hub connection when unauthenticated', async () => {
		await service.connect();

		expect(createdConnections).toHaveLength(0);
		expect(service.connectionState()).toBe('disconnected');
	});

	it('connects with JWT accessTokenFactory, receives updates, and caps recentUpdates', async () => {
		signIn('jwt-signalr-123');
		const received: PaymentStatusUpdate[] = [];
		service.updates$.subscribe((u) => received.push(u));

		await service.connect();

		expect(service.connectionState()).toBe('connected');
		expect(capturedUrls[0]).toBe(API_BASE_URLS.SIGNALR_HUB);
		expect(capturedTokenFactories[0]()).toBe('jwt-signalr-123');

		const totalToEmit = MAX_RECENT_REALTIME_UPDATES + 3;
		for (let idx = 1; idx <= totalToEmit; idx++) {
			createdConnections[0].emitStatusChange(
				makePaymentUpdate({ paymentId: `PAY-${idx}` })
			);
		}

		expect(received).toHaveLength(totalToEmit);
		expect(service.lastUpdate()?.paymentId).toBe(`PAY-${totalToEmit}`);
		expect(service.recentUpdates()).toHaveLength(
			MAX_RECENT_REALTIME_UPDATES
		);
		expect(service.recentUpdates()[0].paymentId).toBe(`PAY-${totalToEmit}`);
	});

	it('tracks reconnecting, reconnected, clean close, and error close transitions', async () => {
		signIn();
		await service.connect();

		const conn = createdConnections[0];
		conn.triggerReconnecting(new Error('Network blip'));
		expect(service.connectionState()).toBe('reconnecting');

		conn.triggerReconnected('conn-2');
		expect(service.connectionState()).toBe('connected');
		expect(service.errorMessage()).toBeNull();

		conn.triggerClose(new Error('Hub closed unexpectedly'));
		expect(service.connectionState()).toBe('error');
		expect(service.errorMessage()).toBe('Hub closed unexpectedly');

		await service.connect();
		createdConnections[1].triggerClose();
		expect(service.connectionState()).toBe('disconnected');
	});

	it('surfaces connection startup errors without throwing', async () => {
		signIn();
		TestBed.resetTestingModule();
		const failingConn = new FakeHubConnection();
		failingConn.startMock.mockRejectedValueOnce(
			new Error('401 Unauthorized')
		);

		TestBed.configureTestingModule({
			providers: [
				provideHttpClient(),
				provideHttpClientTesting(),
				{
					provide: SIGNALR_CONNECTION_FACTORY,
					useValue: () => failingConn,
				},
			],
		});

		const localAuth = TestBed.inject(AuthService);
		const localService = TestBed.inject(PaymentRealtimeService);
		httpTesting = TestBed.inject(HttpTestingController);

		localAuth.switchPersona('Family').subscribe();
		httpTesting
			.expectOne(`${API_BASE_URLS.BILLING}/api/auth/demo-token`)
			.flush({
				token: 'jwt-err',
				role: 'Family',
				userId: 'fam-001',
				displayName: 'Jordan',
				email: 'jordan@example.com',
			});

		await localService.connect();

		expect(localService.connectionState()).toBe('error');
		expect(localService.errorMessage()).toBe('401 Unauthorized');
	});

	it('stops previous hub connection cleanly when reconnecting or disconnecting', async () => {
		signIn('jwt-first');
		await service.connect();
		const firstConn = createdConnections[0];

		firstConn.stopMock.mockRejectedValueOnce(new Error('Already closed'));
		await service.connect();

		expect(firstConn.stopMock).toHaveBeenCalledTimes(1);
		expect(createdConnections).toHaveLength(2);
		expect(service.connectionState()).toBe('connected');

		// Stale close event from old connection must not overwrite active state.
		firstConn.triggerClose(new Error('Stale disconnect'));
		expect(service.connectionState()).toBe('connected');

		service.ngOnDestroy();
		expect(createdConnections[1].stopMock).toHaveBeenCalledTimes(1);
		expect(service.connectionState()).toBe('disconnected');
	});

	it('builds a real SignalR HubConnection via createDefaultSignalRConnection', () => {
		const realConnection = createDefaultSignalRConnection(
			API_BASE_URLS.SIGNALR_HUB,
			() => 'jwt-real'
		);

		expect(realConnection).toBeDefined();
		expect(typeof realConnection.start).toBe('function');
		expect(typeof realConnection.stop).toBe('function');
	});
});
