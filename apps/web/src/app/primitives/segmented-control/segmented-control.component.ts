import {
	ChangeDetectionStrategy,
	Component,
	input,
	output,
} from '@angular/core';

export interface SegmentedOption<T extends string = string> {
	readonly value: T;
	readonly label: string;
}

const SELECTED_BUTTON_CLASSES =
	'border-slate-900 bg-slate-900 text-white shadow-xs hover:bg-slate-800 forced-colors:border-[Highlight] forced-colors:outline-1 forced-colors:outline-[Highlight]';
const UNSELECTED_BUTTON_CLASSES =
	'border-transparent bg-white text-slate-700 hover:bg-slate-100 hover:text-slate-900';
const BASE_BUTTON_CLASSES =
	'rounded-md border px-3 py-1.5 text-sm font-medium transition-colors focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-blue-600 disabled:cursor-not-allowed disabled:opacity-50';

/**
 * Net-new domain-agnostic accessible segmented button-group primitive for mutually-exclusive options.
 * Implements WAI-ARIA `role="group"` with native `<button type="button">` controls and
 * `aria-current="true"` on the active option (omitted on inactive options so screen readers
 * like NVDA announce `"button"` / `"button current"` instead of jarring `"not pressed"` chatter),
 * standard Tab / Shift+Tab focus traversal and Enter / Space activation, and WCAG 1.4.10 wrapping.
 * Staged for extraction to `@jjbenak/accessible-ui-primitives` at the end of Phase 5.
 */
@Component({
	selector: 'ui-segmented-control',
	standalone: true,
	changeDetection: ChangeDetectionStrategy.OnPush,
	template: `
		<div
			role="group"
			[attr.aria-label]="ariaLabel()"
			class="inline-flex flex-wrap items-center gap-1 rounded-lg border border-slate-300 bg-slate-50 p-1"
		>
			@for (option of options(); track option.value) {
				<button
					type="button"
					[disabled]="disabled()"
					[attr.aria-current]="
						selectedValue() === option.value ? 'true' : null
					"
					[class]="getButtonClasses(option.value)"
					(click)="handleSelect(option.value)"
				>
					{{ option.label }}
				</button>
			}
		</div>
	`,
})
export class SegmentedControlComponent<T extends string = string> {
	readonly options = input.required<readonly SegmentedOption<T>[]>();
	readonly selectedValue = input<T | null>(null);
	readonly ariaLabel = input.required<string>();
	readonly disabled = input<boolean>(false);

	readonly selectionChange = output<T>();

	protected getButtonClasses(value: T): string {
		const toneClasses =
			this.selectedValue() === value
				? SELECTED_BUTTON_CLASSES
				: UNSELECTED_BUTTON_CLASSES;
		return `${BASE_BUTTON_CLASSES} ${toneClasses}`;
	}

	protected handleSelect(value: T): void {
		if (this.disabled()) {
			return;
		}
		this.selectionChange.emit(value);
	}
}
