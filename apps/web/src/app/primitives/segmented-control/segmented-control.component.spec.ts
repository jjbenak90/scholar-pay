import '@testing-library/jest-dom/vitest';
import { render, screen } from '@testing-library/angular';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';
import {
	SegmentedControlComponent,
	type SegmentedOption,
} from './segmented-control.component';

const PERSONA_OPTIONS: readonly SegmentedOption<'Family' | 'Admin'>[] = [
	{ value: 'Family', label: 'Family' },
	{ value: 'Admin', label: 'Admin' },
];

describe('SegmentedControlComponent (net-new accessible-ui-primitives candidate)', () => {
	it('renders named group, reflects aria-current="true" only on active option, and emits selectionChange on click', async () => {
		const user = userEvent.setup();
		const onSelect = vi.fn();

		await render(SegmentedControlComponent, {
			inputs: {
				options: PERSONA_OPTIONS,
				selectedValue: 'Family',
				ariaLabel: 'Demo persona switcher',
			},
			on: {
				selectionChange: onSelect,
			},
		});

		expect(
			screen.getByRole('group', { name: /demo persona switcher/i })
		).toBeInTheDocument();

		const familyBtn = screen.getByRole('button', { name: 'Family' });
		const adminBtn = screen.getByRole('button', { name: 'Admin' });

		expect(familyBtn).toHaveAttribute('aria-current', 'true');
		expect(familyBtn).not.toHaveAttribute('aria-pressed');
		expect(adminBtn).not.toHaveAttribute('aria-current');
		expect(adminBtn).not.toHaveAttribute('aria-pressed');

		await user.click(adminBtn);
		expect(onSelect).toHaveBeenCalledWith('Admin');
	});

	it('uses standard Tab / Shift+Tab navigation and Enter / Space activation without arrow-key hijacking', async () => {
		const user = userEvent.setup();
		const onSelect = vi.fn();

		await render(SegmentedControlComponent, {
			inputs: {
				options: PERSONA_OPTIONS,
				selectedValue: 'Family',
				ariaLabel: 'Demo persona switcher',
			},
			on: {
				selectionChange: onSelect,
			},
		});

		const familyBtn = screen.getByRole('button', { name: 'Family' });
		const adminBtn = screen.getByRole('button', { name: 'Admin' });

		await user.tab();
		expect(familyBtn).toHaveFocus();

		await user.keyboard('{ArrowRight}{ArrowLeft}{Home}{End}');
		expect(familyBtn).toHaveFocus();

		await user.tab();
		expect(adminBtn).toHaveFocus();

		await user.keyboard('{Enter}');
		expect(onSelect).toHaveBeenCalledWith('Admin');

		await user.tab({ shift: true });
		expect(familyBtn).toHaveFocus();

		await user.keyboard(' ');
		expect(onSelect).toHaveBeenCalledWith('Family');
	});

	it('disables all buttons and blocks selectionChange when disabled is true', async () => {
		const user = userEvent.setup();
		const onSelect = vi.fn();

		await render(SegmentedControlComponent, {
			inputs: {
				options: PERSONA_OPTIONS,
				selectedValue: null,
				ariaLabel: 'Demo persona switcher',
				disabled: true,
			},
			on: {
				selectionChange: onSelect,
			},
		});

		const familyBtn = screen.getByRole('button', { name: 'Family' });
		const adminBtn = screen.getByRole('button', { name: 'Admin' });

		expect(familyBtn).toBeDisabled();
		expect(adminBtn).toBeDisabled();

		await user.click(familyBtn);
		expect(onSelect).not.toHaveBeenCalled();
	});
});
