'use strict';
// Demo Shop: a small app for the Selenium-trace-viewer samples. Session and cart live in
// localStorage; products, login and orders go through the /api endpoints so traces show
// real network traffic (including one failing request).

const store = {
  get user() { return localStorage.getItem('user'); },
  set user(v) { v ? localStorage.setItem('user', v) : localStorage.removeItem('user'); },
  get cart() { return JSON.parse(localStorage.getItem('cart') || '[]'); },
  set cart(v) { localStorage.setItem('cart', JSON.stringify(v)); },
};
const $ = sel => document.querySelector(sel);
const euro = n => '€' + n.toFixed(2);

async function api(path, body) {
  const res = await fetch(path, body === undefined ? {} : {
    method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body),
  });
  const data = await res.json().catch(() => ({}));
  if (!res.ok) throw Object.assign(new Error(data.error || res.statusText), { status: res.status });
  return data;
}

function requireUser() {
  if (!store.user) { location.href = '/'; return false; }
  return true;
}

// ── Sign in ───────────────────────────────────────────────────────────────
function loginPage() {
  $('#login-form').addEventListener('submit', async e => {
    e.preventDefault();
    const error = $('#login-error');
    error.hidden = true;
    try {
      const { name } = await api('/api/login', { username: $('#username').value, password: $('#password').value });
      store.user = name;
      store.cart = [];
      console.info('Signed in as ' + name);
      location.href = '/products.html';
    } catch (err) {
      error.textContent = err.message;
      error.hidden = false;
      console.warn('Sign-in failed: ' + err.message);
    }
  });
}

// ── Products ──────────────────────────────────────────────────────────────
function productsPage() {
  if (!requireUser()) return;
  $('#account-name').textContent = store.user;
  $('#sign-out').addEventListener('click', () => { store.user = null; location.href = '/'; });
  updateBadge();

  let request = 0;
  async function load() {
    const id = ++request;
    const q = encodeURIComponent($('#search').value.trim());
    const category = encodeURIComponent($('#category').value);
    $('#status').textContent = 'Loading products…';
    $('#status').hidden = false;
    const products = await api(`/api/products?q=${q}&category=${category}`);
    if (id !== request) return; // a newer search is in flight
    render(products);
  }

  function render(products) {
    const grid = $('#products');
    grid.innerHTML = '';
    $('#status').textContent = products.length ? `${products.length} products` : 'No products match.';
    for (const p of products) {
      const card = document.createElement('article');
      card.className = 'product card';
      card.dataset.testid = 'product-' + p.id;
      card.innerHTML = `<img src="/img/${p.image}" alt="">
        <h3>${p.name}</h3><p class="category">${p.category}</p><p class="price">${euro(p.price)}</p>
        <button type="button" data-testid="add-${p.id}" ${p.inStock ? '' : 'disabled'}>${p.inStock ? 'Add to cart' : 'Sold out'}</button>`;
      card.querySelector('button').addEventListener('click', () => addToCart(p));
      grid.appendChild(card);
    }
  }

  let debounce;
  $('#search').addEventListener('input', () => { clearTimeout(debounce); debounce = setTimeout(load, 250); });
  $('#category').addEventListener('change', load);
  load();

  api('/api/recommendations')
    .then(r => { $('#reco-status').textContent = r.items.join(', '); })
    .catch(err => {
      $('#reco-status').textContent = 'Recommendations are unavailable right now.';
      console.error('Recommendations failed: HTTP ' + err.status);
    });
}

function addToCart(product) {
  const cart = store.cart;
  const line = cart.find(l => l.id === product.id);
  if (line) line.qty++; else cart.push({ id: product.id, name: product.name, price: product.price, qty: 1 });
  store.cart = cart;
  updateBadge();
  console.log(`Added ${product.name} to cart`);
}

function updateBadge() {
  $('#cart-count').textContent = store.cart.reduce((n, l) => n + l.qty, 0);
}

// ── Cart ──────────────────────────────────────────────────────────────────
function cartPage() {
  if (!requireUser()) return;
  const body = $('#cart-table tbody');
  const checkout = document.querySelector('[data-testid="checkout"]');

  function render() {
    const cart = store.cart;
    body.innerHTML = '';
    for (const l of cart) {
      const tr = document.createElement('tr');
      tr.dataset.testid = 'line-' + l.id;
      tr.innerHTML = `<td class="name">${l.name}</td>
        <td><input type="number" class="qty" min="1" value="${l.qty}" aria-label="Quantity of ${l.name}"></td>
        <td class="num line-total">${euro(l.price * l.qty)}</td>
        <td class="num"><button type="button" class="remove">Remove</button></td>`;
      tr.querySelector('.qty').addEventListener('change', e => {
        // Empty while the user is still typing: wait for a number.
        if (e.target.value === '') return;
        l.qty = Math.max(1, parseInt(e.target.value, 10) || 1);
        e.target.value = l.qty;
        store.cart = cart;
        tr.querySelector('.line-total').textContent = euro(l.price * l.qty);
        updateTotals();
      });
      tr.querySelector('.remove').addEventListener('click', () => { store.cart = cart.filter(x => x !== l); render(); });
      body.appendChild(tr);
    }
    updateTotals();
  }

  function updateTotals() {
    const cart = store.cart;
    $('#empty').hidden = cart.length > 0;
    $('#total').textContent = euro(cart.reduce((sum, l) => sum + l.price * l.qty, 0));
    checkout.disabled = cart.length === 0;
  }

  checkout.addEventListener('click', async () => {
    checkout.disabled = true;
    const { orderId } = await api('/api/orders', { user: store.user, items: store.cart });
    store.cart = [];
    render();
    const done = $('#confirmation');
    done.textContent = `Order ${orderId} confirmed. Thank you, ${store.user}!`;
    done.hidden = false;
    console.info('Order placed: ' + orderId);
  });
  render();
}

({ login: loginPage, products: productsPage, cart: cartPage })[document.body.dataset.page]();
