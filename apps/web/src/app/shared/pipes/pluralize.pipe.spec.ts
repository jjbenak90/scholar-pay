import { describe, expect, it } from 'vitest';
import { PluralizePipe, pluralize } from './pluralize.pipe';

describe('pluralize and PluralizePipe', () => {
	const pipe = new PluralizePipe();

	it.each([
		[0, 'exception', 'exceptions', 'exceptions'],
		[1, 'exception', 'exceptions', 'exception'],
		[2, 'exception', 'exceptions', 'exceptions'],
		[-1, 'item', 'items', 'items'],
	])(
		'pluralizes count %i (%s / %s) as %s',
		(count, singular, plural, expected) => {
			expect(pipe.transform(count, singular, plural)).toBe(expected);
			expect(pluralize(count, singular, plural)).toBe(expected);
		}
	);
});
