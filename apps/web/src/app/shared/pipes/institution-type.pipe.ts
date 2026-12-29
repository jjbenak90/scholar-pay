import { Pipe, type PipeTransform } from '@angular/core';
import type { InstitutionType } from '../../core/models/domain.models';

const INSTITUTION_TYPE_LABELS: Readonly<Record<InstitutionType, string>> = {
	K12: 'K-12',
	HigherEd: 'Higher-Ed',
} as const;

const DEFAULT_INSTITUTION_FALLBACK = 'Institution' as const;

export function formatInstitutionType(
	institutionType: InstitutionType | null | undefined,
	fallback: string = DEFAULT_INSTITUTION_FALLBACK
): string {
	if (!institutionType) {
		return fallback;
	}
	return INSTITUTION_TYPE_LABELS[institutionType] ?? fallback;
}

@Pipe({
	name: 'institutionType',
	standalone: true,
	pure: true,
})
export class InstitutionTypePipe implements PipeTransform {
	transform(
		institutionType: InstitutionType | null | undefined,
		fallback: string = DEFAULT_INSTITUTION_FALLBACK
	): string {
		return formatInstitutionType(institutionType, fallback);
	}
}
