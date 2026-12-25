import { inject } from '@angular/core';
import { type CanActivateFn, Router } from '@angular/router';
import { AuthService } from '../services/auth.service';

export const DEFAULT_FAMILY_ROUTE = '/family' as const;

export const adminGuard: CanActivateFn = () => {
	const authService = inject(AuthService);
	if (authService.isAdmin()) {
		return true;
	}

	const router = inject(Router);
	return router.createUrlTree([DEFAULT_FAMILY_ROUTE]);
};
