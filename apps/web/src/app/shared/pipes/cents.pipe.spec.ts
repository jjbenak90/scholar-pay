import { describe, expect, it } from 'vitest';
import { EMPTY_MONEY_PLACEHOLDER } from '../../core/constants/domain.constants';
import { CentsPipe, formatCents } from './cents.pipe';

describe('formatCents and CentsPipe', () => {
	const pipe = new CentsPipe();

	it.each<{
		label: string;
		cents: number | null | undefined;
		signed?: boolean;
		currency?: string;
		expected: string;
	}>([
		{
			label: 'standard K-12 installment',
			cents: 84_450,
			expected: '$844.50',
		},
		{
			label: 'standard Higher-Ed installment',
			cents: 157_125,
			expected: '$1,571.25',
		},
		{ label: 'zero cents', cents: 0, expected: '$0.00' },
		{ label: 'single cent', cents: 1, expected: '$0.01' },
		{ label: 'sub-dollar cents', cents: 99, expected: '$0.99' },
		{
			label: 'large tuition total',
			cents: 1_234_567_89,
			expected: '$1,234,567.89',
		},
		{ label: 'negative drift', cents: -250, expected: '-$2.50' },
		{
			label: 'negative zero treated as zero',
			cents: -0,
			expected: '$0.00',
		},
		{
			label: 'signed positive drift',
			cents: 250,
			signed: true,
			expected: '+$2.50',
		},
		{
			label: 'signed negative drift',
			cents: -250,
			signed: true,
			expected: '-$2.50',
		},
		{
			label: 'signed zero has no plus sign',
			cents: 0,
			signed: true,
			expected: '$0.00',
		},
		{
			label: 'truncates fractional input safely',
			cents: 1234.9,
			expected: '$12.34',
		},
		{
			label: 'non-USD currency code',
			cents: 50_000,
			currency: 'EUR',
			expected: '€500.00',
		},
		{
			label: 'null input falls back to em dash',
			cents: null,
			expected: EMPTY_MONEY_PLACEHOLDER,
		},
		{
			label: 'undefined input falls back to em dash',
			cents: undefined,
			expected: EMPTY_MONEY_PLACEHOLDER,
		},
		{
			label: 'NaN input falls back to em dash',
			cents: Number.NaN,
			expected: EMPTY_MONEY_PLACEHOLDER,
		},
		{
			label: 'Infinity input falls back to em dash',
			cents: Number.POSITIVE_INFINITY,
			expected: EMPTY_MONEY_PLACEHOLDER,
		},
		{
			label: 'negative Infinity input falls back to em dash',
			cents: Number.NEGATIVE_INFINITY,
			expected: EMPTY_MONEY_PLACEHOLDER,
		},
	])(
		'formats $label ($cents) as $expected',
		({ cents, signed, currency, expected }) => {
			expect(formatCents(cents, { signed, currency })).toBe(expected);
			expect(pipe.transform(cents, currency, signed)).toBe(expected);
		}
	);

	it('respects custom fallback and blank currency/locale overrides', () => {
		expect(formatCents(null, { fallback: 'N/A' })).toBe('N/A');
		expect(formatCents(4200, { currency: '   ', locale: '   ' })).toBe(
			'$42.00'
		);
	});
});
