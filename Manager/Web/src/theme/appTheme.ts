import { theme as antTheme, type ThemeConfig } from 'antd';

/** Brand colour; matches the flag icon and primary buttons. */
export const BRAND_COLOR = '#3b5bfd';

/** Page background and surface colours, shared by every view so the app reads as one product. */
export const surfaces = {
  light: { page: '#f5f6f8', container: '#ffffff', border: '#e6e8ec', header: 'rgba(255, 255, 255, 0.85)' },
  dark: { page: '#0d0f14', container: '#15181f', border: '#252a33', header: 'rgba(21, 24, 31, 0.85)' },
} as const;

export function surfacesFor(isDark: boolean) {
  return isDark ? surfaces.dark : surfaces.light;
}

/** The one antd theme of the Manager: every page passes it to its ConfigProvider. */
export function appTheme(isDark: boolean): ThemeConfig {
  const s = surfacesFor(isDark);
  return {
    algorithm: isDark ? antTheme.darkAlgorithm : antTheme.defaultAlgorithm,
    token: {
      colorPrimary: BRAND_COLOR,
      colorInfo: BRAND_COLOR,
      colorSuccess: '#12a150',
      colorError: '#e5484d',
      colorWarning: '#f5a524',
      borderRadius: 8,
      borderRadiusSM: 6,
      borderRadiusLG: 12,
      colorBgLayout: s.page,
      colorBgContainer: s.container,
      colorBgElevated: isDark ? '#1b1f27' : '#ffffff',
      colorBorder: isDark ? '#2e3440' : '#dfe2e7',
      colorBorderSecondary: s.border,
      fontFamily:
        "Inter, -apple-system, BlinkMacSystemFont, 'Segoe UI', Roboto, 'Helvetica Neue', Arial, sans-serif",
      fontFamilyCode: "'JetBrains Mono', 'SF Mono', Menlo, Consolas, monospace",
      controlHeight: 34,
      boxShadowTertiary: isDark
        ? '0 1px 2px rgba(0, 0, 0, 0.4)'
        : '0 1px 2px rgba(16, 24, 40, 0.04), 0 1px 3px rgba(16, 24, 40, 0.06)',
    },
    components: {
      Layout: { headerBg: s.header, bodyBg: s.page, headerPadding: '0 24px', headerHeight: 56 },
      Card: { headerFontSize: 15, paddingLG: 20 },
      Table: {
        headerBg: isDark ? '#181c24' : '#f8f9fb',
        headerColor: isDark ? 'rgba(255, 255, 255, 0.65)' : '#5b6271',
        headerSplitColor: 'transparent',
        rowHoverBg: isDark ? 'rgba(59, 91, 253, 0.10)' : 'rgba(59, 91, 253, 0.05)',
        borderColor: s.border,
        cellPaddingBlock: 10,
        bodySortBg: 'transparent',
        headerSortActiveBg: isDark ? '#1d222b' : '#f1f3f6',
        headerSortHoverBg: isDark ? '#1d222b' : '#f1f3f6',
      },
      Tag: { defaultBg: isDark ? '#20242d' : '#f2f4f7' },
      Menu: { horizontalItemSelectedColor: BRAND_COLOR, itemBg: 'transparent' },
      Tabs: { horizontalItemPadding: '10px 0' },
      Button: { primaryShadow: 'none', defaultShadow: 'none', dangerShadow: 'none', fontWeight: 500 },
    },
  };
}
