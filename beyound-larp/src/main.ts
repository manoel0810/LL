import './styles/tokens.css'
import './styles/shell.css'
import './styles/components.css'
import { mount } from 'svelte'
import App from './App.svelte'

const target = document.getElementById('app')
if (!target) {
  throw new Error('Root #app element not found')
}

mount(App, { target })
