import { defineConfig } from 'vitepress'

// Published at https://chrizpro.github.io/Folio/ by .github/workflows/docs.yml.
export default defineConfig({
  title: 'Folio',
  description: 'A lightweight PDF workbench: view, print, organize, create, annotate, read aloud and sign PDFs.',
  base: '/Folio/',
  lang: 'en-US',
  cleanUrls: true,
  lastUpdated: true,
  head: [['link', { rel: 'icon', type: 'image/png', href: '/Folio/favicon.png' }]],

  themeConfig: {
    logo: '/logo.png',

    nav: [
      { text: 'Guide', link: '/guide/getting-started', activeMatch: '/guide/' },
      { text: 'Reference', link: '/reference/shortcuts', activeMatch: '/reference/' },
      { text: 'Download', link: 'https://github.com/chrizpro/Folio/releases' },
    ],

    sidebar: [
      {
        text: 'Getting started',
        items: [
          { text: 'Install and first look', link: '/guide/getting-started' },
          { text: 'Opening and viewing', link: '/guide/viewing' },
        ],
      },
      {
        text: 'Working with PDFs',
        items: [
          { text: 'Organizing pages', link: '/guide/organizing' },
          { text: 'Creating PDFs', link: '/guide/creating' },
          { text: 'Notes and highlights', link: '/guide/notes' },
          { text: 'Selecting and reading aloud', link: '/guide/reading-aloud' },
          { text: 'Signing', link: '/guide/signing' },
          { text: 'Assistant', link: '/guide/assistant' },
          { text: 'Settings', link: '/guide/settings' },
        ],
      },
      {
        text: 'Reference',
        items: [
          { text: 'Keyboard shortcuts', link: '/reference/shortcuts' },
          { text: 'Known limits and FAQ', link: '/reference/faq' },
          { text: 'Building from source', link: '/reference/building' },
        ],
      },
    ],

    socialLinks: [{ icon: 'github', link: 'https://github.com/chrizpro/Folio' }],

    search: { provider: 'local' },

    editLink: {
      pattern: 'https://github.com/chrizpro/Folio/edit/main/docs/:path',
      text: 'Suggest a change to this page',
    },

    outline: { level: [2, 3] },

    footer: {
      message: 'Released under the MIT License. Screenshots show the sample file that ships with the repository.',
      copyright: 'Copyright © 2026 chrizpro',
    },
  },
})
