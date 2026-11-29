'use strict';
const items=[...document.querySelectorAll('.reveal')];
const reduce=window.matchMedia('(prefers-reduced-motion: reduce)');
if(reduce.matches||!('IntersectionObserver'in window)){items.forEach(item=>item.classList.add('is-visible'));}else{const observer=new IntersectionObserver(entries=>{for(const entry of entries){if(!entry.isIntersecting)continue;entry.target.classList.add('is-visible');observer.unobserve(entry.target);}},{threshold:.12});items.forEach(item=>observer.observe(item));}
