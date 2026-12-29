import { describe, expect, it } from 'vitest';
import type { InstitutionType } from '../../core/models/domain.models';
import {
	InstitutionTypePipe,
	formatInstitutionType,
} from './institution-type.pipe';

describe('formatInstitutionType and InstitutionTypePipe', () => {
	const pipe = new InstitutionTypePipe();

	it.each<[InstitutionType | null | undefined, string | undefined, string]>([
		['K12', undefined, 'K-12'],
		['HigherEd', undefined, 'Higher-Ed'],
		[null, undefined, 'Institution'],
		[undefined, undefined, 'Institution'],
		[null, 'Unknown', 'Unknown'],
	])(
		'formats %j with fallback %j as %s',
		(institutionType, fallback, expected) => {
			expect(pipe.transform(institutionType, fallback)).toBe(expected);
			expect(formatInstitutionType(institutionType, fallback)).toBe(
				expected
			);
		}
	);
});
