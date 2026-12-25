import { Pipe, type PipeTransform } from '@angular/core';
import {
	CENTS_PER_DOLLAR,
	DEFAULT_CURRENCY,
	DEFAULT_LOCALE,
	EMPTY_MONEY_PLACEHOLDER,
} from '../../core/constants/domain.constants';

export interface FormatCentsOptions {
	readonly currency?: string;
	readonly signed?: boolean;
	readonly locale?: string;
	readonly fallback?: string;
}

export function formatCents(
	amountCents: number | null | undefined,
	options: FormatCentsOptions = {}
): string {
	const fallback = options.fallback ?? EMPTY_MONEY_PLACEHOLDER;

	if (amountCents === null || amountCents === undefined) {
		return fallback;
	}

	if (!Number.isFinite(amountCents)) {
		return fallback;
	}

	const normalizedCents = Math.trunc(amountCents);
	const currency = options.currency?.trim() || DEFAULT_CURRENCY;
	const locale = options.locale?.trim() || DEFAULT_LOCALE;
	const absoluteDollars = Math.abs(normalizedCents) / CENTS_PER_DOLLAR;

	const formattedMagnitude = new Intl.NumberFormat(locale, {
		style: 'currency',
		currency,
		minimumFractionDigits: 2,
		maximumFractionDigits: 2,
	}).format(absoluteDollars);

	if (normalizedCents < 0) {
		return `-${formattedMagnitude}`;
	}

	if (options.signed && normalizedCents > 0) {
		return `+${formattedMagnitude}`;
	}

	return formattedMagnitude;
}

@Pipe({
	name: 'cents',
	standalone: true,
	pure: true,
})
export class CentsPipe implements PipeTransform {
	transform(
		amountCents: number | null | undefined,
		currency: string = DEFAULT_CURRENCY,
		signed = false
	): string {
		return formatCents(amountCents, { currency, signed });
	}
}
