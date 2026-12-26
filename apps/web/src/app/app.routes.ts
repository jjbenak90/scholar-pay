import type { Routes } from '@angular/router';
import { adminGuard } from './core/guards/admin.guard';
import { PortalPlaceholderComponent } from './shared/components/portal-placeholder.component';

export const routes: Routes = [
	{
		path: '',
		pathMatch: 'full',
		redirectTo: 'family',
	},
	{
		path: 'family',
		component: PortalPlaceholderComponent,
		data: {
			heading: 'Family Tuition Portal',
			description:
				'View K-12 and Higher-Ed tuition enrollments, submit idempotent installment payments, manage Autopay, and save tokenized payment methods.',
		},
	},
	{
		path: 'admin/plans',
		canActivate: [adminGuard],
		component: PortalPlaceholderComponent,
		data: {
			heading: 'Admin Plans & Autopay Operations',
			description:
				'Configure K-12 and Higher-Ed payment plan templates and trigger on-demand Autopay batch sweeps.',
		},
	},
	{
		path: 'admin/reconciliation',
		canActivate: [adminGuard],
		component: PortalPlaceholderComponent,
		data: {
			heading: 'Chaos Simulator & Reconciliation Hub',
			description:
				'Inject live processor faults, run reconciliation sweeps, inspect internal vs. gateway JSON diffs, and execute audited triage actions.',
		},
	},
	{
		path: '**',
		redirectTo: 'family',
	},
];
