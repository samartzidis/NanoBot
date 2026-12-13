import React from 'react';
import { JsonFormsDispatch } from '@jsonforms/react';
import { OwnPropsOfControl, UISchemaElement } from '@jsonforms/core';
import { Box, Link } from '@mui/material';

// Draws a control as usual, with a link under it that opens in a new tab.
// Enable it on a Control in the UI schema with: options: { link: { href: '...', text: '...' } }
// (SystemConfig.tsx registers it for every control that has this option.)

interface LinkOption {
  href: string;
  text: string;
}

const getLink = (uischema: UISchemaElement | undefined): LinkOption | undefined =>
  (uischema?.options as { link?: LinkOption } | undefined)?.link;

const LinkedControlRenderer: React.FC<OwnPropsOfControl> = ({ uischema, schema, path, enabled, renderers, cells }) => {
  const link = getLink(uischema)!;
  // Without the link option, the dispatch picks the control's normal renderer instead of this one.
  const options = { ...uischema!.options };
  delete options.link;
  const plainUischema = { ...uischema!, options };

  return (
    <Box>
      <JsonFormsDispatch
        uischema={plainUischema}
        schema={schema!}
        path={path}
        enabled={enabled}
        renderers={renderers}
        cells={cells}
      />
      <Link href={link.href} target="_blank" rel="noopener" variant="body2">
        {link.text}
      </Link>
    </Box>
  );
};

export default LinkedControlRenderer;
