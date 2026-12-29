import {
	DestroyRef,
	Directive,
	ElementRef,
	afterEveryRender,
	inject,
	input,
	signal,
} from '@angular/core';

/**
 * Net-new WCAG 2.1.1 / 2.2 AA scrollable region primitive (eligible for `@jjbenak/accessible-ui-primitives`).
 *
 * Makes an `overflow-x-auto` / `overflow-y-auto` container keyboard-focusable (`tabindex="0"`)
 * with an accessible name (`role="group"` + `aria-labelledby` / `aria-label`) ONLY when its
 * rendered content actually overflows its box (`scrollWidth > clientWidth` or
 * `scrollHeight > clientHeight`).
 *
 * When the container does not overflow (e.g. wide desktop viewports), all four attributes are
 * omitted so keyboard users never encounter unnecessary Tab stops and screen readers never
 * announce empty wrapper groups.
 */
@Directive({
	selector: '[uiScrollableRegion]',
	standalone: true,
	host: {
		'[attr.tabindex]': 'isOverflowing() ? 0 : null',
		'[attr.role]': 'isOverflowing() ? "group" : null',
		'[attr.aria-labelledby]':
			'isOverflowing() ? scrollableLabelledBy() : null',
		'[attr.aria-label]':
			'isOverflowing() && !scrollableLabelledBy() ? scrollableLabel() : null',
	},
})
export class ScrollableRegionDirective {
	private readonly elementRef = inject<ElementRef<HTMLElement>>(ElementRef);
	private readonly destroyRef = inject(DestroyRef);

	/** ID of an existing heading or label element that names the region while overflowing. */
	readonly scrollableLabelledBy = input<string | null>(null);

	/** Fallback accessible name used while overflowing when `scrollableLabelledBy` is omitted. */
	readonly scrollableLabel = input<string | null>(null);

	/** Reactive overflow state reflected onto host keyboard/ARIA attributes. */
	readonly isOverflowing = signal(false);

	private resizeObserver: ResizeObserver | null = null;
	private observedChild: Element | null = null;
	private fallbackWindowListener: (() => void) | null = null;

	constructor() {
		this.setupObservers();

		afterEveryRender({
			read: () => {
				this.syncObservedChild();
				this.updateOverflow();
			},
		});

		this.destroyRef.onDestroy(() => {
			this.resizeObserver?.disconnect();
			this.resizeObserver = null;
			this.observedChild = null;
			if (this.fallbackWindowListener && typeof window !== 'undefined') {
				window.removeEventListener(
					'resize',
					this.fallbackWindowListener
				);
				this.fallbackWindowListener = null;
			}
		});
	}

	private setupObservers(): void {
		const host = this.elementRef.nativeElement;

		if (typeof ResizeObserver !== 'undefined') {
			this.resizeObserver = new ResizeObserver(() => {
				this.updateOverflow();
			});
			this.resizeObserver.observe(host);
			this.syncObservedChild();
			return;
		}

		if (typeof window !== 'undefined') {
			this.fallbackWindowListener = () => {
				this.updateOverflow();
			};
			window.addEventListener('resize', this.fallbackWindowListener, {
				passive: true,
			});
		}
	}

	private syncObservedChild(): void {
		if (!this.resizeObserver) {
			return;
		}

		const nextChild = this.elementRef.nativeElement.firstElementChild;
		if (nextChild === this.observedChild) {
			return;
		}

		if (this.observedChild) {
			this.resizeObserver.unobserve(this.observedChild);
		}
		if (nextChild) {
			this.resizeObserver.observe(nextChild);
		}
		this.observedChild = nextChild;
	}

	private updateOverflow(): void {
		const el = this.elementRef.nativeElement;
		const overflows =
			el.scrollWidth > el.clientWidth ||
			el.scrollHeight > el.clientHeight;
		this.isOverflowing.set(overflows);
	}
}
