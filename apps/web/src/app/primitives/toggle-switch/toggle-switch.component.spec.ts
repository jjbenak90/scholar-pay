import '@testing-library/jest-dom/vitest';
import { render, screen } from '@testing-library/angular';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';
import { ToggleSwitchComponent } from './toggle-switch.component';

describe('ToggleSwitchComponent (net-new accessible-ui-primitives candidate)', () => {
	it('renders an accessible switch with aria-checked, hint description, and emits inverted boolean on click', async () => {
		const user = userEvent.setup();
		const onToggle = vi.fn();

		await render(ToggleSwitchComponent, {
			inputs: {
				id: 'autopay-enr-1',
				label: 'Enable Autopay',
				hint: 'Automatically pays installments on the due date.',
				checked: false,
			},
			on: {
				checkedChange: onToggle,
			},
		});

		const switchControl = screen.getByRole('switch', {
			name: 'Enable Autopay',
		});
		expect(switchControl).toHaveAttribute('id', 'autopay-enr-1');
		expect(switchControl).toHaveAttribute('aria-checked', 'false');
		expect(switchControl).toHaveAccessibleDescription(
			'Automatically pays installments on the due date.'
		);
		expect(screen.getByText('Off')).toBeInTheDocument();

		await user.click(switchControl);
		expect(onToggle).toHaveBeenCalledWith(true);
	});

	it('toggles via keyboard Space and Enter when checked is true', async () => {
		const user = userEvent.setup();
		const onToggle = vi.fn();

		await render(ToggleSwitchComponent, {
			inputs: {
				label: 'Drop settlement webhooks',
				checked: true,
			},
			on: {
				checkedChange: onToggle,
			},
		});

		const switchControl = screen.getByRole('switch', {
			name: 'Drop settlement webhooks',
		});
		expect(switchControl).toHaveAttribute('aria-checked', 'true');
		expect(screen.getByText('On')).toBeInTheDocument();

		await user.tab();
		expect(switchControl).toHaveFocus();

		await user.keyboard(' ');
		expect(onToggle).toHaveBeenNthCalledWith(1, false);

		await user.keyboard('{Enter}');
		expect(onToggle).toHaveBeenNthCalledWith(2, false);
	});

	it('prevents interaction when disabled is true', async () => {
		const user = userEvent.setup();
		const onToggle = vi.fn();

		await render(ToggleSwitchComponent, {
			inputs: {
				label: 'Autopay toggle',
				checked: false,
				disabled: true,
			},
			on: {
				checkedChange: onToggle,
			},
		});

		const switchControl = screen.getByRole('switch', {
			name: 'Autopay toggle',
		});
		expect(switchControl).toBeDisabled();

		await user.click(switchControl);
		expect(onToggle).not.toHaveBeenCalled();
	});
});
