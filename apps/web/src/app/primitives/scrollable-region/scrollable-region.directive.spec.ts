import { ChangeDetectionStrategy, Component, signal } from '@angular/core';
import { render, screen } from '@testing-library/angular';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { ScrollableRegionDirective } from './scrollable-region.directive';

@Component({
	selector: 'app-scrollable-region-host',
	standalone: true,
	imports: [ScrollableRegionDirective],
	changeDetection: ChangeDetectionStrategy.OnPush,
	template: `
		<h2 id="table-heading">Installment Schedule</h2>
		<div
			data-testid="scrollable-wrapper"
			uiScrollableRegion
			[scrollableLabelledBy]="labelledBy()"
			[scrollableLabel]="label()"
		>
			@if (showContent()) {
				<table>
					<tr>
						<td>Row 1</td>
					</tr>
				</table>
			}
		</div>
	`,
})
class ScrollableRegionHostComponent {
	readonly labelledBy = signal<string | null>('table-heading');
	readonly label = signal<string | null>('Fallback label');
	readonly showContent = signal(true);
}

function setDimensions(
	el: HTMLElement,
	dims: {
		clientWidth: number;
		scrollWidth: number;
		clientHeight: number;
		scrollHeight: number;
	}
): void {
	Object.defineProperty(el, 'clientWidth', {
		configurable: true,
		value: dims.clientWidth,
	});
	Object.defineProperty(el, 'scrollWidth', {
		configurable: true,
		value: dims.scrollWidth,
	});
	Object.defineProperty(el, 'clientHeight', {
		configurable: true,
		value: dims.clientHeight,
	});
	Object.defineProperty(el, 'scrollHeight', {
		configurable: true,
		value: dims.scrollHeight,
	});
}

describe('ScrollableRegionDirective (net-new accessible-ui-primitives candidate)', () => {
	const originalResizeObserver = globalThis.ResizeObserver;

	afterEach(() => {
		globalThis.ResizeObserver = originalResizeObserver;
		vi.restoreAllMocks();
	});

	it('omits tabindex, role, and ARIA name when content does not overflow', async () => {
		const observed: Element[] = [];
		const disconnect = vi.fn();

		class MockResizeObserver {
			observe(target: Element): void {
				observed.push(target);
			}
			unobserve(): void {
				// no-op
			}
			disconnect(): void {
				disconnect();
			}
		}

		globalThis.ResizeObserver =
			MockResizeObserver as unknown as typeof ResizeObserver;

		const { fixture } = await render(ScrollableRegionHostComponent);
		const wrapper = screen.getByTestId('scrollable-wrapper');
		setDimensions(wrapper, {
			clientWidth: 800,
			scrollWidth: 800,
			clientHeight: 200,
			scrollHeight: 200,
		});
		fixture.detectChanges();

		expect(wrapper.getAttribute('tabindex')).toBeNull();
		expect(wrapper.getAttribute('role')).toBeNull();
		expect(wrapper.getAttribute('aria-labelledby')).toBeNull();
		expect(wrapper.getAttribute('aria-label')).toBeNull();
		expect(observed.length).toBeGreaterThanOrEqual(1);

		fixture.destroy();
		expect(disconnect).toHaveBeenCalledTimes(1);
	});

	it('applies tabindex="0", role="group", and aria-labelledby while horizontally overflowing and removes them when overflow ends', async () => {
		const observerHolder: { callback: ResizeObserverCallback | null } = {
			callback: null,
		};
		const unobserve = vi.fn();

		class MockResizeObserver {
			constructor(cb: ResizeObserverCallback) {
				observerHolder.callback = cb;
			}
			observe(): void {
				// no-op
			}
			unobserve(target: Element): void {
				unobserve(target);
			}
			disconnect(): void {
				// no-op
			}
		}

		globalThis.ResizeObserver =
			MockResizeObserver as unknown as typeof ResizeObserver;

		const { fixture } = await render(ScrollableRegionHostComponent);
		const wrapper = screen.getByTestId('scrollable-wrapper');

		setDimensions(wrapper, {
			clientWidth: 360,
			scrollWidth: 640,
			clientHeight: 200,
			scrollHeight: 200,
		});
		observerHolder.callback?.([], {} as ResizeObserver);
		fixture.detectChanges();

		expect(wrapper.getAttribute('tabindex')).toBe('0');
		expect(wrapper.getAttribute('role')).toBe('group');
		expect(wrapper.getAttribute('aria-labelledby')).toBe('table-heading');
		expect(wrapper.getAttribute('aria-label')).toBeNull();

		// Toggling child content exercises syncObservedChild unobserve path
		fixture.componentInstance.showContent.set(false);
		fixture.detectChanges();
		expect(unobserve).toHaveBeenCalledTimes(1);

		// Restoring desktop width removes all focus/group attributes
		setDimensions(wrapper, {
			clientWidth: 800,
			scrollWidth: 640,
			clientHeight: 200,
			scrollHeight: 200,
		});
		observerHolder.callback?.([], {} as ResizeObserver);
		fixture.detectChanges();

		expect(wrapper.getAttribute('tabindex')).toBeNull();
		expect(wrapper.getAttribute('role')).toBeNull();
		expect(wrapper.getAttribute('aria-labelledby')).toBeNull();
	});

	it('uses aria-label fallback for vertical overflow when scrollableLabelledBy is null, and supports window resize fallback when ResizeObserver is unavailable', async () => {
		globalThis.ResizeObserver =
			undefined as unknown as typeof ResizeObserver;

		const { fixture } = await render(ScrollableRegionHostComponent);
		fixture.componentInstance.labelledBy.set(null);
		fixture.componentInstance.label.set('Scrollable schedule');
		fixture.detectChanges();

		const wrapper = screen.getByTestId('scrollable-wrapper');
		setDimensions(wrapper, {
			clientWidth: 500,
			scrollWidth: 500,
			clientHeight: 150,
			scrollHeight: 420,
		});

		window.dispatchEvent(new Event('resize'));
		fixture.detectChanges();

		expect(wrapper.getAttribute('tabindex')).toBe('0');
		expect(wrapper.getAttribute('role')).toBe('group');
		expect(wrapper.getAttribute('aria-label')).toBe('Scrollable schedule');
		expect(wrapper.getAttribute('aria-labelledby')).toBeNull();

		fixture.destroy();
	});
});
