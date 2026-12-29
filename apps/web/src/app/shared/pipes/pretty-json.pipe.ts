import { Pipe, type PipeTransform } from '@angular/core';

const DEFAULT_EMPTY_JSON_PLACEHOLDER = '—' as const;
const JSON_INDENT_SPACES = 2 as const;

export function formatPrettyJson(
	rawJson: string | null | undefined,
	emptyPlaceholder: string = DEFAULT_EMPTY_JSON_PLACEHOLDER
): string {
	if (!rawJson || !rawJson.trim()) {
		return emptyPlaceholder;
	}

	try {
		const parsed: unknown = JSON.parse(rawJson);
		return JSON.stringify(parsed, null, JSON_INDENT_SPACES);
	} catch {
		return rawJson;
	}
}

@Pipe({
	name: 'prettyJson',
	standalone: true,
	pure: true,
})
export class PrettyJsonPipe implements PipeTransform {
	transform(
		rawJson: string | null | undefined,
		emptyPlaceholder: string = DEFAULT_EMPTY_JSON_PLACEHOLDER
	): string {
		return formatPrettyJson(rawJson, emptyPlaceholder);
	}
}
