import { defineCollection } from 'astro:content';
import { z } from 'astro/zod';
import { docsLoader } from '@astrojs/starlight/loaders';
import { docsSchema, i18nSchema } from '@astrojs/starlight/schema';
import { i18nLoader } from '@astrojs/starlight/loaders';

export const collections = {
  i18n: defineCollection({ loader: i18nLoader(), schema: i18nSchema() }),
  docs: defineCollection({
    loader: docsLoader(),
    schema: docsSchema({
      extend: z.object({
        grammars: z.array(z.string()).optional(),
        diagnostics: z.array(z.string()).optional(),
        related: z.array(z.string()).optional(),
        implementation: z.array(z.string()).optional(),
        sources: z.array(z.string()).optional(),
      }),
    }),
  }),
};
