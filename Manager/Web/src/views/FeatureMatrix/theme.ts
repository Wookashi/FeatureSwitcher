import { useContext } from 'react';
import { ThemeModeContext, type ThemeMode } from '../../theme/themeContext';

export type { ThemeMode };

/** The app-wide light/dark mode and its toggle; provided by ThemeModeProvider in App. */
export function useTheme(): [ThemeMode, () => void] {
  const context = useContext(ThemeModeContext);
  if (!context) throw new Error('useTheme must be used inside ThemeModeProvider');
  return [context.themeMode, context.toggleTheme];
}
