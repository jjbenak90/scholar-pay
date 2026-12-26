import { TestBed } from '@angular/core/testing';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import {
	DEFAULT_REANNOUNCE_DELAY_MS,
	LiveAnnouncerService,
} from './live-announcer.service';

describe('LiveAnnouncerService', () => {
	let service: LiveAnnouncerService;

	beforeEach(() => {
		vi.useFakeTimers();
		TestBed.configureTestingModule({});
		service = TestBed.inject(LiveAnnouncerService);
	});

	afterEach(() => {
		service.ngOnDestroy();
		vi.runOnlyPendingTimers();
		vi.useRealTimers();
	});

	it('routes polite and assertive channels independently and ignores blank messages', () => {
		service.announce('   ');
		expect(service.politeMessage()).toBe('');
		expect(service.assertiveMessage()).toBe('');

		service.announce('  Payment submitted.  ');
		expect(service.politeMessage()).toBe('Payment submitted.');
		expect(service.assertiveMessage()).toBe('');

		service.announce('  Gateway 503 error.  ', 'assertive');
		expect(service.politeMessage()).toBe('Payment submitted.');
		expect(service.assertiveMessage()).toBe('Gateway 503 error.');
	});

	it('clears and restores identical consecutive announcements after 20ms so screen readers re-announce', () => {
		service.announce('Replay succeeded.');
		expect(service.politeMessage()).toBe('Replay succeeded.');

		service.announce('Replay succeeded.');
		expect(service.politeMessage()).toBe('');

		vi.advanceTimersByTime(DEFAULT_REANNOUNCE_DELAY_MS - 1);
		expect(service.politeMessage()).toBe('');

		vi.advanceTimersByTime(1);
		expect(service.politeMessage()).toBe('Replay succeeded.');
	});

	it('cancels superseded re-announcement timers and resets state on clearAnnouncements', () => {
		service.announce('Alert once.', 'assertive');
		service.announce('Alert once.', 'assertive');
		expect(service.assertiveMessage()).toBe('');

		service.announce('New alert.', 'assertive');
		expect(service.assertiveMessage()).toBe('New alert.');

		vi.advanceTimersByTime(DEFAULT_REANNOUNCE_DELAY_MS);
		expect(service.assertiveMessage()).toBe('New alert.');

		service.clearAnnouncements();
		expect(service.politeMessage()).toBe('');
		expect(service.assertiveMessage()).toBe('');
	});
});
