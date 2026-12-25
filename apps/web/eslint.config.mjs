// @ts-check
import eslint from '@eslint/js';
import angular from 'angular-eslint';
import eslintConfigPrettier from 'eslint-config-prettier';
import playwright from 'eslint-plugin-playwright';
import tseslint from 'typescript-eslint';

export default tseslint.config(
	{
		ignores: [
			'dist/**',
			'.angular/**',
			'coverage/**',
			'playwright-report/**',
			'test-results/**',
		],
	},
	{
		files: ['**/*.ts'],
		extends: [
			eslint.configs.recommended,
			...tseslint.configs.recommended,
			...angular.configs.tsRecommended,
		],
		processor: angular.processInlineTemplates,
		rules: {
			'no-nested-ternary': 'error',
			'@typescript-eslint/no-explicit-any': 'error',
			'@angular-eslint/prefer-on-push-component-change-detection':
				'error',
			'@typescript-eslint/consistent-type-imports': [
				'error',
				{ prefer: 'type-imports', fixStyle: 'inline-type-imports' },
			],
		},
	},
	{
		files: ['src/app/primitives/**/*.ts'],
		rules: {
			'no-restricted-imports': [
				'error',
				{
					patterns: [
						{
							group: [
								'../core/*',
								'../../core/*',
								'../../../core/*',
								'../features/*',
								'../../features/*',
								'../../../features/*',
								'../shared/*',
								'../../shared/*',
								'../../../shared/*',
							],
							message:
								'Eligible UI primitives in src/app/primitives/ must stay domain-agnostic for extraction to accessible_ui_primitives.',
						},
					],
				},
			],
		},
	},
	{
		files: ['e2e/**/*.ts'],
		extends: [playwright.configs['flat/recommended']],
	},
	{
		files: ['**/*.html'],
		extends: [
			...angular.configs.templateRecommended,
			...angular.configs.templateAccessibility,
		],
		rules: {},
	},
	eslintConfigPrettier
);
