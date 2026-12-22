import { ChangeDetectionStrategy, Component, signal } from '@angular/core';
import { RouterOutlet } from '@angular/router';

@Component({
	selector: 'app-root',
	imports: [RouterOutlet],
	templateUrl: './app.html',
	changeDetection: ChangeDetectionStrategy.OnPush,
})
export class App {
	protected readonly appName = signal('ScholarPay');
	protected readonly statusMessage = signal(
		'Application shell ready for Family and Admin portals.'
	);
}
