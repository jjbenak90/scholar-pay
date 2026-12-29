import { Pipe, type PipeTransform } from '@angular/core';

export function pluralize(
	count: number,
	singular: string,
	plural: string
): string {
	return count === 1 ? singular : plural;
}

@Pipe({
	name: 'pluralize',
	standalone: true,
	pure: true,
})
export class PluralizePipe implements PipeTransform {
	transform(count: number, singular: string, plural: string): string {
		return pluralize(count, singular, plural);
	}
}
