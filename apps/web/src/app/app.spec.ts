import '@testing-library/jest-dom/vitest';
import { render, screen } from '@testing-library/angular';
import userEvent from '@testing-library/user-event';
import { App } from './app';

describe('App', () => {
	it('renders the accessible landmarks, skip link, and polite status region', async () => {
		await render(App);

		const skipLink = await screen.findByRole('link', {
			name: /skip to main content/i,
		});
		expect(skipLink).toHaveAttribute('href', '#main-content');

		expect(screen.getByRole('banner')).toBeInTheDocument();
		expect(
			screen.getByRole('navigation', { name: /primary/i })
		).toBeInTheDocument();
		expect(screen.getByRole('main')).toHaveAttribute('id', 'main-content');
		expect(screen.getByRole('main')).toHaveAttribute('tabindex', '-1');
		expect(
			screen.getByRole('heading', { level: 1, name: /scholarpay/i })
		).toBeInTheDocument();
		expect(screen.getByRole('status')).toHaveTextContent(
			/application shell ready/i
		);
		expect(screen.queryByRole('alert')).not.toBeInTheDocument();
	});

	it('moves keyboard focus onto the skip link on first Tab press', async () => {
		const user = userEvent.setup();
		await render(App);

		await user.tab();

		const skipLink = await screen.findByRole('link', {
			name: /skip to main content/i,
		});
		expect(skipLink).toHaveFocus();
	});
});
