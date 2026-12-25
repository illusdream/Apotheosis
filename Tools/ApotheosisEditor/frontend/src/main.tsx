import { StrictMode } from 'react';
import { createRoot } from 'react-dom/client';
import {
  ActionIcon, Alert, Badge, Button, ColorInput, createTheme, Divider, MantineProvider,
  Menu, Modal, NumberInput, Popover, ScrollArea, Select, Slider, Switch, TextInput, Tooltip,
  type MantineColorsTuple,
} from '@mantine/core';
import '@mantine/core/styles.css';
import './styles/theme.css';
import { App } from './App';
import { registerEditorModule } from './modules/registry';
import { animationModule } from './modules/animation';
import { skeletonModule } from './modules/skeleton';
import { timelineModule } from './modules/timeline';

const mdIndigo: MantineColorsTuple = [
  '#E8EAF6', '#C5CAE9', '#9FA8DA', '#7986CB', '#5C6BC0',
  '#3F51B5', '#3949AB', '#303F9F', '#283593', '#1A237E',
];

const mdTeal: MantineColorsTuple = [
  '#E0F2F1', '#B2DFDB', '#80CBC4', '#4DB6AC', '#26A69A',
  '#009688', '#00897B', '#00796B', '#00695C', '#004D40',
];

const editorTheme = createTheme({
  primaryColor: 'indigo',
  primaryShade: 5,
  defaultRadius: 'xs',
  radius: { xs: '4px', sm: '4px', md: '6px', lg: '8px', xl: '12px' },
  colors: { indigo: mdIndigo, teal: mdTeal },
  fontFamily: "'Inter', 'Segoe UI', 'Microsoft YaHei UI', system-ui, sans-serif",
  fontFamilyMonospace: "'JetBrains Mono', 'Cascadia Code', Consolas, monospace",
  fontSizes: { xs: '11.5px', sm: '12px', md: '13px', lg: '14px', xl: '16px' },
  spacing: { xs: '6px', sm: '8px', md: '12px', lg: '16px', xl: '20px' },
  components: {
    Button: Button.extend({ defaultProps: { size: 'xs' } }),
    ActionIcon: ActionIcon.extend({ defaultProps: { size: 'xs' } }),
    Badge: Badge.extend({ defaultProps: { size: 'xs', radius: 'xs' } }),
    TextInput: TextInput.extend({ defaultProps: { size: 'xs' } }),
    NumberInput: NumberInput.extend({ defaultProps: { size: 'xs' } }),
    Select: Select.extend({ defaultProps: { size: 'xs', checkIconPosition: 'right', comboboxProps: { zIndex: 1300, shadow: 'sm' } } }),
    ColorInput: ColorInput.extend({ defaultProps: { size: 'xs', popoverProps: { zIndex: 1300 } } }),
    Switch: Switch.extend({ defaultProps: { size: 'xs' } }),
    Slider: Slider.extend({ defaultProps: { size: 'xs' } }),
    Alert: Alert.extend({ defaultProps: { radius: 'xs', p: 'xs' } }),
    Divider: Divider.extend({ defaultProps: { color: '#E0E0E0' } }),
    ScrollArea: ScrollArea.extend({ defaultProps: { scrollbarSize: 6, type: 'hover' } }),
    Tooltip: Tooltip.extend({ defaultProps: { openDelay: 320, withArrow: true, arrowSize: 5, fz: 'xs', zIndex: 1350 } }),
    Menu: Menu.extend({ defaultProps: { zIndex: 1300, shadow: 'sm', withinPortal: true } }),
    Popover: Popover.extend({ defaultProps: { zIndex: 1300, shadow: 'sm', withinPortal: true } }),
    Modal: Modal.extend({ defaultProps: { centered: true, zIndex: 1200, radius: 'sm', padding: 'md', overlayProps: { backgroundOpacity: 0.36, blur: 1.5 } } }),
  },
});

registerEditorModule(skeletonModule);
registerEditorModule(animationModule);
registerEditorModule(timelineModule);

createRoot(document.getElementById('root')!).render(
  <StrictMode>
    <MantineProvider theme={editorTheme} defaultColorScheme="light" forceColorScheme="light">
      <App />
    </MantineProvider>
  </StrictMode>,
);
