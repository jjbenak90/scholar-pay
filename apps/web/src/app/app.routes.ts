import type { Routes } from '@angular/router';
import { adminGuard } from './core/guards/admin.guard';
import { FamilyPortalComponent } from './features/family/family-portal/family-portal.component';

export const routes: Routes = [
	{
		path: '',
		pathMatch: 'full',
		redirectTo: 'family',
	},
	{
		path: 'family',
		component: FamilyPortalComponent,
	},
	{
		path: 'admin/plans',
		canActivate: [adminGuard],
		loadComponent: () =>
			import('./features/admin/admin-plans/admin-plans.component').then(
				(m) => m.AdminPlansComponent
			),
	},
	{
		path: 'admin/reconciliation',
		canActivate: [adminGuard],
		loadComponent: () =>
			import('./features/admin/chaos-reconciliation-hub/chaos-reconciliation-hub.component').then(
				(m) => m.ChaosReconciliationHubComponent
			),
	},
	{
		path: '**',
		redirectTo: 'family',
	},
];
