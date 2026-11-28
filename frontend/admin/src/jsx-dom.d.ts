import 'react';

declare module 'react' {
  interface HTMLAttributes<T> {
    focusgroup?: string;
    focusgroupstart?: string;
  }
  interface ButtonHTMLAttributes<T> {
    commandfor?: string;
    command?: string;
  }
  interface DialogHTMLAttributes<T> {
    closedby?: 'any' | 'closerequest' | 'none';
  }
}
