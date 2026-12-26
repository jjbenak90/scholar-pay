import {
	ChangeDetectionStrategy,
	Component,
	computed,
	input,
	output,
} from '@angular/core';

let nextSwitchId = 0;

const TRACK_ON_CLASSES =
	'border-slate-900 bg-slate-900 forced-colors:border-[Highlight] forced-colors:bg-[Highlight]';
const TRACK_OFF_CLASSES = 'border-slate-400 bg-slate-200';
const THUMB_ON_CLASSES =
	'translate-x-5 bg-white forced-colors:bg-[HighlightText]';
const THUMB_OFF_CLASSES =
	'translate-x-0.5 bg-white forced-colors:bg-[ButtonText]';

/**
 * Net-new domain-agnostic WAI-ARIA Switch primitive (`role="switch"` + `aria-checked`).
 * Pairs track color with visible On/Off text (WCAG 1.4.1), preserves CSS borders/outlines
 * under Windows High Contrast (`forced-colors: active`), and relies on native `<button>`
 * Tab / Space / Enter keyboard behavior without custom key hijacking.
 * Staged for extraction to `@jjbenak/accessible-ui-primitives` at the end of Phase 5.
 */
@Component({
	selector: 'ui-toggle-switch',
	standalone: true,
	changeDetection: ChangeDetectionStrategy.OnPush,
	template: `
		<div class="flex items-start justify-between gap-3">
			<div class="min-w-0">
				<span
					[attr.id]="labelId()"
					class="block text-sm font-medium text-slate-900"
				>
					{{ label() }}
				</span>
				@if (hint(); as hintText) {
					<span
						[attr.id]="hintId()"
						class="mt-0.5 block text-xs text-slate-600"
					>
						{{ hintText }}
					</span>
				}
			</div>

			<button
				type="button"
				role="switch"
				[attr.id]="resolvedId()"
				[attr.aria-checked]="checked()"
				[attr.aria-labelledby]="labelId()"
				[attr.aria-describedby]="hint() ? hintId() : null"
				[disabled]="disabled()"
				(click)="handleToggle()"
				class="inline-flex shrink-0 items-center gap-2 rounded-full border border-transparent py-0.5 pr-1 pl-0.5 text-xs font-semibold text-slate-800 focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-blue-600 disabled:cursor-not-allowed disabled:opacity-50"
			>
				<span
					aria-hidden="true"
					[class]="trackClasses()"
					class="relative inline-flex h-6 w-11 items-center rounded-full border transition-colors"
				>
					<span
						[class]="thumbClasses()"
						class="inline-block h-4 w-4 transform rounded-full border border-slate-400 transition-transform"
					></span>
				</span>
				<span aria-hidden="true" class="min-w-6 text-left">
					{{ checked() ? onLabel() : offLabel() }}
				</span>
			</button>
		</div>
	`,
})
export class ToggleSwitchComponent {
	private readonly autoId = `ui-toggle-switch-${++nextSwitchId}`;

	readonly label = input.required<string>();
	readonly checked = input<boolean>(false);
	readonly disabled = input<boolean>(false);
	readonly hint = input<string | null>(null);
	readonly id = input<string | null>(null);
	readonly onLabel = input<string>('On');
	readonly offLabel = input<string>('Off');

	readonly checkedChange = output<boolean>();

	protected readonly resolvedId = computed(() => {
		const explicit = this.id()?.trim();
		return explicit ? explicit : this.autoId;
	});

	protected readonly labelId = computed(() => `${this.resolvedId()}-label`);
	protected readonly hintId = computed(() => `${this.resolvedId()}-hint`);

	protected readonly trackClasses = computed(() =>
		this.checked() ? TRACK_ON_CLASSES : TRACK_OFF_CLASSES
	);

	protected readonly thumbClasses = computed(() =>
		this.checked() ? THUMB_ON_CLASSES : THUMB_OFF_CLASSES
	);

	protected handleToggle(): void {
		if (this.disabled()) {
			return;
		}

		this.checkedChange.emit(!this.checked());
	}
}
