import { SxProps, Theme } from '@mui/material';

// Wrap a <JsonForms> settings form in a Box with this sx. It adds space between the fields,
// so each field's floating label clears the border of the field above it.
export const jsonFormsSx: SxProps<Theme> = {
  '& .MuiFormControl-root': { mt: 1.5 },
};
