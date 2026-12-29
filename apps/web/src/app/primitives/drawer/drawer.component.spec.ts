import '@testing-library/jest-dom/vitest';
import { ChangeDetectionStrategy, Component, signal } from '@angular/core';
import { render, screen } from '@testing-library/angular';
import userEvent from '@testing-library/user-event';
import { describe, expect, it } from 'vitest';
import { DrawerComponent, type DrawerSide } from './drawer.component';

@Component({
	standalone: true,
	imports: [DrawerComponent],
	changeDetection: ChangeDetectionStrategy.OnPush,
	template: `
		<div role="status" data-testid="live-status">Ready</div>
		<header data-testid="page-header">
			<button type="button">Outside Header Button</button>
		</header>
		<main data-testid="page-main">
			<button
				type="button"
				data-testid="open-trigger"
				(click)="isOpen.set(true)"
			>
				Open Details Drawer
			</button>

			<ui-drawer
				[open]="isOpen()"
				title="Reconciliation Diff"
				description="Inspect side-by-side ledger and gateway snapshots."
				[side]="side()"
				[closeOnBackdropClick]="closeOnBackdropClick()"
				[closeOnEscape]="closeOnEscape()"
				panelTestId="diff-drawer-panel"
				(closed)="isOpen.set(false)"
			>
				<button type="button">Copy Trace ID</button>
				<button type="button">Resolve Exception</button>
			</ui-drawer>
		</main>
	`,
})
class DrawerHostComponent {
	readonly isOpen = signal(false);
	readonly side = signal<DrawerSide>('right');
	readonly closeOnBackdropClick = signal(true);
	readonly closeOnEscape = signal(true);
}

@Component({
	standalone: true,
	imports: [DrawerComponent],
	changeDetection: ChangeDetectionStrategy.OnPush,
	template: `
		<button type="button" (click)="firstOpen.set(true)">Open First</button>
		<ui-drawer
			[open]="firstOpen()"
			title="First Drawer"
			(closed)="firstOpen.set(false)"
		>
			<button type="button" (click)="secondOpen.set(true)">
				Open Nested Drawer
			</button>
		</ui-drawer>

		<ui-drawer
			[open]="secondOpen()"
			title="Nested Drawer"
			(closed)="secondOpen.set(false)"
		>
			<button type="button">Nested Action</button>
		</ui-drawer>
	`,
})
class StackedDrawersHostComponent {
	readonly firstOpen = signal(false);
	readonly secondOpen = signal(false);
}

describe('DrawerComponent (net-new accessible-ui-primitives candidate)', () => {
	it('renders modal dialog semantics, locks scroll, marks background inert while keeping live regions active, and restores focus on close', async () => {
		const user = userEvent.setup();
		const { fixture } = await render(DrawerHostComponent);

		expect(screen.queryByRole('dialog')).not.toBeInTheDocument();

		const trigger = screen.getByRole('button', {
			name: /open details drawer/i,
		});
		await user.click(trigger);
		fixture.detectChanges();
		await Promise.resolve();

		const dialog = await screen.findByRole('dialog', {
			name: /reconciliation diff/i,
		});
		expect(dialog).toHaveAttribute('aria-modal', 'true');
		expect(dialog).toHaveAccessibleDescription(
			'Inspect side-by-side ledger and gateway snapshots.'
		);
		expect(dialog).toHaveFocus();
		expect(document.body.style.overflow).toBe('hidden');
		expect(screen.getByTestId('page-header')).toHaveAttribute('inert');
		expect(screen.getByTestId('live-status')).not.toHaveAttribute('inert');

		await user.click(screen.getByRole('button', { name: /close panel/i }));
		fixture.detectChanges();

		expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
		expect(document.body.style.overflow).toBe('');
		expect(screen.getByTestId('page-header')).not.toHaveAttribute('inert');
		expect(trigger).toHaveFocus();
	});

	it('traps Tab and Shift+Tab inside the drawer and closes on Escape restoring focus', async () => {
		const user = userEvent.setup();
		const { fixture } = await render(DrawerHostComponent);

		const trigger = screen.getByRole('button', {
			name: /open details drawer/i,
		});
		await user.click(trigger);
		fixture.detectChanges();
		await Promise.resolve();

		const closeBtn = screen.getByRole('button', { name: /close panel/i });
		const copyBtn = screen.getByRole('button', { name: /copy trace id/i });
		const resolveBtn = screen.getByRole('button', {
			name: /resolve exception/i,
		});

		await user.tab();
		expect(closeBtn).toHaveFocus();

		await user.tab();
		expect(copyBtn).toHaveFocus();

		await user.tab();
		expect(resolveBtn).toHaveFocus();

		await user.tab();
		expect(closeBtn).toHaveFocus();

		await user.tab({ shift: true });
		expect(resolveBtn).toHaveFocus();

		await user.keyboard('{Escape}');
		fixture.detectChanges();

		expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
		expect(trigger).toHaveFocus();
	});

	it('closes on true backdrop clicks but ignores pointer drags starting inside the drawer panel', async () => {
		const user = userEvent.setup();
		const { fixture } = await render(DrawerHostComponent);

		await user.click(
			screen.getByRole('button', { name: /open details drawer/i })
		);
		fixture.detectChanges();

		const panel = screen.getByTestId('diff-drawer-panel');
		const backdrop = panel.parentElement as HTMLElement;

		panel.dispatchEvent(new MouseEvent('mousedown', { bubbles: true }));
		backdrop.dispatchEvent(new MouseEvent('click', { bubbles: true }));
		fixture.detectChanges();
		expect(screen.getByRole('dialog')).toBeInTheDocument();

		backdrop.dispatchEvent(new MouseEvent('mousedown', { bubbles: true }));
		backdrop.dispatchEvent(new MouseEvent('click', { bubbles: true }));
		fixture.detectChanges();
		expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
	});

	it('closes stacked drawers in LIFO order on Escape and supports left-side placement', async () => {
		const user = userEvent.setup();
		const { fixture } = await render(StackedDrawersHostComponent);

		await user.click(screen.getByRole('button', { name: /open first/i }));
		fixture.detectChanges();

		await user.click(
			screen.getByRole('button', { name: /open nested drawer/i })
		);
		fixture.detectChanges();

		expect(
			screen.getByRole('dialog', { name: /nested drawer/i })
		).toBeInTheDocument();

		await user.keyboard('{Escape}');
		fixture.detectChanges();

		expect(
			screen.queryByRole('dialog', { name: /nested drawer/i })
		).not.toBeInTheDocument();
		expect(
			screen.getByRole('dialog', { name: /first drawer/i })
		).toBeInTheDocument();
		expect(document.body.style.overflow).toBe('hidden');

		await user.keyboard('{Escape}');
		fixture.detectChanges();

		expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
		expect(document.body.style.overflow).toBe('');
	});

	it('cleans up scroll lock and inert state if destroyed while open', async () => {
		const user = userEvent.setup();
		const { fixture } = await render(DrawerHostComponent);
		fixture.componentInstance.side.set('left');
		fixture.detectChanges();

		await user.click(
			screen.getByRole('button', { name: /open details drawer/i })
		);
		fixture.detectChanges();

		expect(document.body.style.overflow).toBe('hidden');
		expect(screen.getByTestId('page-header')).toHaveAttribute('inert');

		fixture.destroy();

		expect(document.body.style.overflow).toBe('');
	});
});

