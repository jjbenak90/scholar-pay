import { DOCUMENT } from '@angular/common';
import {
	ChangeDetectionStrategy,
	Component,
	DestroyRef,
	ElementRef,
	computed,
	effect,
	inject,
	input,
	output,
	viewChild,
} from '@angular/core';

export type DrawerSide = 'right' | 'left';

const FOCUSABLE_SELECTOR = [
	'a[href]',
	'button:not([disabled])',
	'input:not([disabled]):not([type="hidden"])',
	'select:not([disabled])',
	'textarea:not([disabled])',
	'[tabindex]:not([tabindex="-1"])',
].join(', ');

const SKIP_INERT_TAGS = new Set([
	'SCRIPT',
	'STYLE',
	'LINK',
	'META',
	'NOSCRIPT',
]);

let nextDrawerInstanceId = 0;
const openDrawerStack: symbol[] = [];
const inertRefCounts = new WeakMap<Element, number>();
let activeScrollLockCount = 0;
let previousBodyOverflow: string | null = null;

function isLiveRegionElement(element: Element): boolean {
	const role = element.getAttribute('role');
	if (role === 'status' || role === 'alert' || role === 'log') {
		return true;
	}
	const ariaLive = element.getAttribute('aria-live');
	return ariaLive === 'polite' || ariaLive === 'assertive';
}

function isFocusableVisible(element: HTMLElement): boolean {
	if (element.hasAttribute('disabled') || element.hasAttribute('inert')) {
		return false;
	}
	if (element.getAttribute('aria-hidden') === 'true') {
		return false;
	}
	return element.tabIndex >= 0;
}

function getFocusableElements(container: HTMLElement): HTMLElement[] {
	return Array.from(
		container.querySelectorAll<HTMLElement>(FOCUSABLE_SELECTOR)
	).filter(isFocusableVisible);
}

function acquireInertOnBackground(
	hostElement: HTMLElement,
	body: HTMLElement
): HTMLElement[] {
	const marked: HTMLElement[] = [];
	let current: HTMLElement | null = hostElement;

	while (current && current !== body) {
		const parent: HTMLElement | null = current.parentElement;
		if (!parent) {
			break;
		}
		for (const child of Array.from(parent.children)) {
			if (
				child === current ||
				!(child instanceof HTMLElement) ||
				SKIP_INERT_TAGS.has(child.tagName) ||
				isLiveRegionElement(child)
			) {
				continue;
			}
			const prevCount = inertRefCounts.get(child) ?? 0;
			inertRefCounts.set(child, prevCount + 1);
			if (prevCount === 0) {
				child.setAttribute('inert', '');
			}
			marked.push(child);
		}
		current = parent;
	}

	return marked;
}

function releaseInertOnBackground(elements: readonly HTMLElement[]): void {
	for (const element of elements) {
		const currentCount = inertRefCounts.get(element) ?? 0;
		const nextCount = Math.max(0, currentCount - 1);
		if (nextCount === 0) {
			inertRefCounts.delete(element);
			element.removeAttribute('inert');
		} else {
			inertRefCounts.set(element, nextCount);
		}
	}
}

function acquireScrollLock(body: HTMLElement): void {
	if (activeScrollLockCount === 0) {
		previousBodyOverflow = body.style.overflow;
		body.style.overflow = 'hidden';
	}
	activeScrollLockCount += 1;
}

function releaseScrollLock(body: HTMLElement): void {
	activeScrollLockCount = Math.max(0, activeScrollLockCount - 1);
	if (activeScrollLockCount === 0) {
		body.style.overflow = previousBodyOverflow ?? '';
		previousBodyOverflow = null;
	}
}

/**
 * Net-new domain-agnostic WAI-ARIA APG slide-over drawer primitive
 * (staged for `@jjbenak/accessible-ui-primitives`).
 *
 * Provides modal dialog semantics (`role="dialog"`, `aria-modal="true"`),
 * Tab/Shift+Tab focus trapping, LIFO Escape handling, safe backdrop clicks,
 * reference-counted background `inert` (preserving live regions), scroll lock,
 * and deterministic focus restoration on close or unmount.
 */
@Component({
	selector: 'ui-drawer',
	standalone: true,
	changeDetection: ChangeDetectionStrategy.OnPush,
	template: `
		@if (open()) {
			<div #backdrop [class]="backdropClasses()">
				<div
					#panel
					role="dialog"
					aria-modal="true"
					tabindex="-1"
					[attr.aria-labelledby]="titleId"
					[attr.aria-describedby]="
						description() ? descriptionId : null
					"
					[attr.data-testid]="panelTestId() ?? null"
					[class]="panelClasses()"
				>
					<div
						class="flex items-start justify-between gap-4 border-b border-slate-200 px-6 py-4"
					>
						<div class="min-w-0">
							<h2
								[id]="titleId"
								class="text-lg font-bold text-slate-900"
							>
								{{ title() }}
							</h2>
							@if (description(); as desc) {
								<p
									[id]="descriptionId"
									class="mt-1 text-sm text-slate-600"
								>
									{{ desc }}
								</p>
							}
						</div>

						<button
							type="button"
							[attr.aria-label]="closeButtonLabel()"
							(click)="handleCloseButtonClick()"
							class="shrink-0 rounded-md border border-slate-300 bg-white px-2.5 py-1.5 text-sm font-semibold text-slate-800 hover:bg-slate-100 focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-blue-600"
						>
							<span aria-hidden="true">✕</span>
						</button>
					</div>

					<div class="flex-1 overflow-y-auto px-6 py-5">
						<ng-content />
					</div>
				</div>
			</div>
		}
	`,
})
export class DrawerComponent {
	readonly open = input.required<boolean>();
	readonly title = input.required<string>();
	readonly description = input<string | undefined>(undefined);
	readonly side = input<DrawerSide>('right');
	readonly closeOnBackdropClick = input<boolean>(true);
	readonly closeOnEscape = input<boolean>(true);
	readonly closeButtonLabel = input<string>('Close panel');
	readonly panelTestId = input<string | undefined>(undefined);
	readonly returnFocusTo = input<HTMLElement | null>(null);

	readonly closed = output<void>();

	private readonly doc = inject(DOCUMENT);
	private readonly hostRef = inject<ElementRef<HTMLElement>>(ElementRef);
	private readonly destroyRef = inject(DestroyRef);

	private readonly backdropRef =
		viewChild<ElementRef<HTMLElement>>('backdrop');
	private readonly panelRef = viewChild<ElementRef<HTMLElement>>('panel');

	private readonly instanceNumber = ++nextDrawerInstanceId;
	private readonly stackToken = Symbol(`ui-drawer-${this.instanceNumber}`);

	protected readonly titleId = `ui-drawer-title-${this.instanceNumber}`;
	protected readonly descriptionId = `ui-drawer-desc-${this.instanceNumber}`;

	protected readonly backdropClasses = computed(() => {
		const alignment =
			this.side() === 'left' ? 'justify-start' : 'justify-end';
		return `fixed inset-0 z-50 flex ${alignment} bg-slate-950/50`;
	});

	protected readonly panelClasses = computed(() => {
		const edgeBorder =
			this.side() === 'left'
				? 'border-r border-slate-200'
				: 'border-l border-slate-200';
		return `flex h-full w-full max-w-2xl flex-col bg-white shadow-2xl ${edgeBorder} focus-visible:outline-2 focus-visible:outline-offset-[-2px] focus-visible:outline-blue-600 forced-colors:border-2 forced-colors:border-[CanvasText]`;
	});

	private isActive = false;
	private backdropMouseDown = false;
	private previouslyFocusedElement: HTMLElement | null = null;
	private inertElements: HTMLElement[] = [];

	private readonly boundKeyDownHandler = (event: KeyboardEvent): void => {
		this.handleDocumentKeyDown(event);
	};

	private readonly boundMouseDownHandler = (event: MouseEvent): void => {
		const backdropEl = this.backdropRef()?.nativeElement;
		this.backdropMouseDown =
			Boolean(backdropEl) && event.target === backdropEl;
	};

	private readonly boundClickHandler = (event: MouseEvent): void => {
		const backdropEl = this.backdropRef()?.nativeElement;
		const clickedBackdrop =
			this.backdropMouseDown &&
			Boolean(backdropEl) &&
			event.target === backdropEl;
		this.backdropMouseDown = false;

		if (clickedBackdrop && this.closeOnBackdropClick()) {
			this.closed.emit();
		}
	};

	constructor() {
		effect(() => {
			const shouldBeOpen = this.open();
			if (shouldBeOpen && !this.isActive) {
				this.activateDrawer();
			} else if (!shouldBeOpen && this.isActive) {
				this.deactivateDrawer();
			}
		});

		this.destroyRef.onDestroy(() => {
			if (this.isActive) {
				this.deactivateDrawer();
			}
		});
	}

	protected handleCloseButtonClick(): void {
		this.closed.emit();
	}

	private activateDrawer(): void {
		this.isActive = true;
		this.backdropMouseDown = false;

		const activeEl = this.doc.activeElement;
		const fallbackTrigger =
			activeEl instanceof HTMLElement && activeEl !== this.doc.body
				? activeEl
				: null;
		this.previouslyFocusedElement = this.returnFocusTo() ?? fallbackTrigger;

		openDrawerStack.push(this.stackToken);
		acquireScrollLock(this.doc.body);
		this.inertElements = acquireInertOnBackground(
			this.hostRef.nativeElement,
			this.doc.body
		);
		this.doc.addEventListener('keydown', this.boundKeyDownHandler);
		this.doc.addEventListener('mousedown', this.boundMouseDownHandler);
		this.doc.addEventListener('click', this.boundClickHandler);

		queueMicrotask(() => {
			if (!this.isActive) {
				return;
			}
			const panelEl = this.panelRef()?.nativeElement;
			panelEl?.focus();
		});
	}

	private deactivateDrawer(): void {
		this.isActive = false;
		this.backdropMouseDown = false;

		this.doc.removeEventListener('keydown', this.boundKeyDownHandler);
		this.doc.removeEventListener('mousedown', this.boundMouseDownHandler);
		this.doc.removeEventListener('click', this.boundClickHandler);

		const stackIndex = openDrawerStack.lastIndexOf(this.stackToken);
		if (stackIndex >= 0) {
			openDrawerStack.splice(stackIndex, 1);
		}
		releaseInertOnBackground(this.inertElements);
		this.inertElements = [];
		releaseScrollLock(this.doc.body);

		const restoreTarget = this.previouslyFocusedElement;
		this.previouslyFocusedElement = null;
		if (restoreTarget && restoreTarget.isConnected) {
			restoreTarget.focus();
		}
	}

	private handleDocumentKeyDown(event: KeyboardEvent): void {
		const topToken = openDrawerStack[openDrawerStack.length - 1];
		if (topToken !== this.stackToken) {
			return;
		}

		if (event.key === 'Escape' && this.closeOnEscape()) {
			event.preventDefault();
			this.closed.emit();
			return;
		}

		if (event.key !== 'Tab') {
			return;
		}

		const panelEl = this.panelRef()?.nativeElement;
		if (!panelEl) {
			return;
		}

		const focusables = getFocusableElements(panelEl);
		if (focusables.length === 0) {
			event.preventDefault();
			panelEl.focus();
			return;
		}

		const firstFocusable = focusables[0];
		const lastFocusable = focusables[focusables.length - 1];
		const activeEl = this.doc.activeElement;

		if (event.shiftKey) {
			if (
				activeEl === firstFocusable ||
				activeEl === panelEl ||
				!panelEl.contains(activeEl)
			) {
				event.preventDefault();
				lastFocusable.focus();
			}
			return;
		}

		if (activeEl === lastFocusable || !panelEl.contains(activeEl)) {
			event.preventDefault();
			firstFocusable.focus();
		}
	}
}
