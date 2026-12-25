import {
	ChangeDetectionStrategy,
	Component,
	computed,
	input,
} from '@angular/core';

export type StatusBadgeTone =
	'neutral' | 'info' | 'warning' | 'success' | 'danger' | 'accent';

const TONE_CLASSES: Readonly<Record<StatusBadgeTone, string>> = {
	neutral: 'border-slate-300 bg-slate-100 text-slate-800',
	info: 'border-sky-300 bg-sky-100 text-sky-900',
	warning: 'border-amber-300 bg-amber-100 text-amber-950',
	success: 'border-emerald-300 bg-emerald-100 text-emerald-900',
	danger: 'border-rose-300 bg-rose-100 text-rose-950',
	accent: 'border-indigo-300 bg-indigo-100 text-indigo-900',
} as const;

const BASE_BADGE_CLASSES =
	'inline-flex items-center gap-1.5 rounded-full border px-2.5 py-0.5 text-xs font-semibold tracking-wide';

/**
 * Domain-agnostic WCAG 1.4.1 status badge primitive.
 * Always pairs color with a distinct decorative icon and explicit visible label so color is never the sole cue.
 * Staged for extraction to `accessible_ui_primitives`.
 */
@Component({
	selector: 'ui-status-badge',
	standalone: true,
	changeDetection: ChangeDetectionStrategy.OnPush,
	template: `
		<span [class]="computedClasses()">
			@if (srPrefix(); as prefix) {
				<span class="sr-only">{{ prefix }} </span>
			}
			<span aria-hidden="true" class="leading-none">{{ icon() }}</span>
			<span>{{ label() }}</span>
		</span>
	`,
})
export class StatusBadgeComponent {
	readonly label = input.required<string>();
	readonly icon = input.required<string>();
	readonly tone = input<StatusBadgeTone>('neutral');
	readonly srPrefix = input<string | null>(null);

	protected readonly computedClasses = computed(
		() => `${BASE_BADGE_CLASSES} ${TONE_CLASSES[this.tone()]}`
	);
}
