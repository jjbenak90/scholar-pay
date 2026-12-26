import { ChangeDetectionStrategy, Component, inject } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { ActivatedRoute } from '@angular/router';
import { map } from 'rxjs';

export interface PortalPlaceholderRouteData {
	readonly heading: string;
	readonly description: string;
}

const DEFAULT_HEADING = 'ScholarPay Portal';
const DEFAULT_DESCRIPTION =
	'Education tuition payment plan orchestration and financial reconciliation workspace.';

@Component({
	selector: 'app-portal-placeholder',
	standalone: true,
	changeDetection: ChangeDetectionStrategy.OnPush,
	template: `
		<section
			aria-labelledby="portal-heading"
			class="rounded-xl border border-slate-200 bg-white p-6 shadow-xs sm:p-8"
		>
			<h1
				id="portal-heading"
				class="text-2xl font-bold tracking-tight text-slate-900"
			>
				{{ routeData().heading }}
			</h1>
			<p class="mt-2 text-base text-slate-700">
				{{ routeData().description }}
			</p>
		</section>
	`,
})
export class PortalPlaceholderComponent {
	private readonly route = inject(ActivatedRoute);

	protected readonly routeData = toSignal(
		this.route.data.pipe(
			map((data) => ({
				heading:
					typeof data['heading'] === 'string'
						? data['heading']
						: DEFAULT_HEADING,
				description:
					typeof data['description'] === 'string'
						? data['description']
						: DEFAULT_DESCRIPTION,
			}))
		),
		{
			initialValue: {
				heading: DEFAULT_HEADING,
				description: DEFAULT_DESCRIPTION,
			},
		}
	);
}
