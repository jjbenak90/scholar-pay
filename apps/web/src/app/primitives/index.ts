/**
 * Staging barrel for NET-NEW domain-agnostic WCAG 2.2 AA UI primitives not yet present
 * in `@jjbenak/accessible-ui-primitives` (React 19).
 * Port these primitives into `@jjbenak/accessible-ui-primitives` at the end of Phase 5.
 */
export { DrawerComponent, type DrawerSide } from './drawer/drawer.component';
export { ScrollableRegionDirective } from './scrollable-region/scrollable-region.directive';
export {
	SegmentedControlComponent,
	type SegmentedOption,
} from './segmented-control/segmented-control.component';
export {
	StatusBadgeComponent,
	type StatusBadgeTone,
} from './status-badge/status-badge.component';
export { ToggleSwitchComponent } from './toggle-switch/toggle-switch.component';
