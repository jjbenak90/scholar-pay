import { describe, expect, it } from 'vitest';
import { PrettyJsonPipe, formatPrettyJson } from './pretty-json.pipe';

describe('formatPrettyJson and PrettyJsonPipe', () => {
	const pipe = new PrettyJsonPipe();

	it('pretty-prints valid JSON strings with 2-space indentation', () => {
		expect(
			pipe.transform('{"paymentId":"PAY-1001","amountCents":84450}')
		).toBe('{\n  "paymentId": "PAY-1001",\n  "amountCents": 84450\n}');
		expect(formatPrettyJson('[1,2,3]')).toBe('[\n  1,\n  2,\n  3\n]');
	});

	it.each([
		[null, undefined, '—'],
		[undefined, undefined, '—'],
		['', undefined, '—'],
		['   \n\t  ', undefined, '—'],
		[null, 'No snapshot recorded.', 'No snapshot recorded.'],
		['   ', 'No webhook received.', 'No webhook received.'],
	])(
		'returns placeholder for empty input %j with placeholder %j',
		(input, placeholder, expected) => {
			expect(pipe.transform(input, placeholder)).toBe(expected);
		}
	);

	it('returns the original string safely when JSON parsing fails', () => {
		expect(pipe.transform('{malformed-json', 'Empty')).toBe(
			'{malformed-json'
		);
		expect(formatPrettyJson('plain text payload', 'Empty')).toBe(
			'plain text payload'
		);
	});
});
