import { render, screen } from '@testing-library/angular';
import { describe, expect, it } from 'vitest';
import {
	StatusBadgeComponent,
	type StatusBadgeTone,
} from './status-badge.component';

describe('StatusBadgeComponent (accessible_ui_primitives candidate)', () => {
	it.each<{
		tone: StatusBadgeTone;
		label: string;
		icon: string;
		expectedClass: string;
	}>([
		{
			tone: 'neutral',
			label: 'Pending',
			icon: '○',
			expectedClass: 'bg-slate-100',
		},
		{ tone: 'info', label: 'Due', icon: '●', expectedClass: 'bg-sky-100' },
		{
			tone: 'warning',
			label: 'Processing',
			icon: '◔',
			expectedClass: 'bg-amber-100',
		},
		{
			tone: 'success',
			label: 'Settled',
			icon: '✓',
			expectedClass: 'bg-emerald-100',
		},
		{
			tone: 'danger',
			label: 'Failed',
			icon: '✕',
			expectedClass: 'bg-rose-100',
		},
		{
			tone: 'accent',
			label: 'Replayed',
			icon: '↻',
			expectedClass: 'bg-indigo-100',
		},
	])(
		'renders $tone tone with visible label, aria-hidden icon, and WCAG non-color pairing',
		async ({ tone, label, icon, expectedClass }) => {
			const { container } = await render(StatusBadgeComponent, {
				inputs: { label, icon, tone },
			});

			const labelElement = screen.getByText(label);
			expect(labelElement).toBeTruthy();

			const iconElement = screen.getByText(icon);
			expect(iconElement.getAttribute('aria-hidden')).toBe('true');

			const badgeRoot = container.querySelector('span');
			expect(badgeRoot?.className).toContain(expectedClass);
			expect(container.querySelector('.sr-only')).toBeNull();
		}
	);

	it('renders an optional visually hidden screen-reader prefix when srPrefix is provided', async () => {
		const { container } = await render(StatusBadgeComponent, {
			inputs: {
				label: 'Critical',
				icon: '▲',
				tone: 'danger',
				srPrefix: 'Severity:',
			},
		});

		const srOnly = container.querySelector('.sr-only');
		expect(srOnly?.textContent?.trim()).toBe('Severity:');
		expect(screen.getByText('Critical')).toBeTruthy();
	});

	it('defaults tone to neutral when omitted', async () => {
		const { container } = await render(StatusBadgeComponent, {
			inputs: { label: 'Queued', icon: '○' },
		});

		const badgeRoot = container.querySelector('span');
		expect(badgeRoot?.className).toContain('bg-slate-100');
	});
});
