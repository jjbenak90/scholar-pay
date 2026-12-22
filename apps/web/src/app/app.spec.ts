import '@testing-library/jest-dom/vitest';
import { render, screen } from '@testing-library/angular';
import { App } from './app';

describe('App', () => {
	it('renders the accessible landmarks, skip link, and portal heading', async () => {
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
		expect(
			screen.getByRole('heading', { level: 1, name: /scholarpay/i })
		).toBeInTheDocument();
		expect(screen.getByRole('status')).toHaveTextContent(
			/application shell ready/i
		);
	});
});
